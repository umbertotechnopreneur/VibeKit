"""Local, bounded diagnostics. Never log OBS credentials or request payloads."""

from __future__ import annotations

import atexit
import faulthandler
import json
import logging
from logging.handlers import RotatingFileHandler
import math
import os
from pathlib import Path
import platform
import queue
import re
import subprocess
import sys
import threading
import traceback
from typing import TextIO
import zipfile

from studio_bridge import BridgeError, host_command


LOGGER_NAME = "umberto_lab"
MAX_LOG_BYTES = 1024 * 1024
LOG_BACKUPS = 3
MAX_CRASH_BYTES = 1024 * 1024
_active: Diagnostics | None = None

_SECRET_PAIR = re.compile(
    r"(?i)([\"']?(?:password|server_password|passwd|token|access_token|"
    r"refresh_token|api[_-]?key|secret|authorization|authentication)[\"']?"
    r"\s*[:=]\s*)(\"[^\"]*\"|'[^']*'|[^\s,;}]+)"
)
_AUTH_HEADER = re.compile(r"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9._~+/=-]+")
_URL_CREDENTIALS = re.compile(r"(https?://)[^\s/@]+:[^\s/@]+@", re.IGNORECASE)
_URL_QUERY = re.compile(r"(https?://[^\s?#]+)\?[^\s]+", re.IGNORECASE)
_SERILOG_FILE = re.compile(r"(?:panel-serilog|host)(?:_\d{3,})?\.log\Z")


def redact(text: str) -> str:
    """Remove common credential forms as a second line of defence.

    Callers must still log operation names rather than request/response bodies,
    titles, configuration dictionaries or arbitrary user content.
    """
    text = _URL_CREDENTIALS.sub(r"\1[redacted]@", text)
    text = _URL_QUERY.sub(r"\1?[redacted]", text)
    text = _AUTH_HEADER.sub(r"\1 [redacted]", text)
    return _SECRET_PAIR.sub(r"\1[redacted]", text)


class RedactingFormatter(logging.Formatter):
    def format(self, record: logging.LogRecord) -> str:
        return redact(super().format(record))

    def formatException(self, exc_info):
        kind, _, stack = exc_info
        frames = [f"  {frame.name}:{frame.lineno}" for frame in traceback.extract_tb(stack)[-24:]]
        return "\n".join(["Traceback:", *frames, kind.__name__])


class SerilogHandler(logging.Handler):
    """Forward trusted event metadata without making GTK wait for the sink."""

    def __init__(self, filename: Path):
        process_options = {"umask": 0o077} if os.name == "posix" else {}
        self.process = subprocess.Popen(
            [*host_command(), "--log-stdin", str(filename)],
            stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
            encoding="utf-8", **process_options,
        )
        self.pending = queue.Queue(maxsize=256)
        self.finished = threading.Event()
        self.worker = threading.Thread(target=self._write, name="serilog", daemon=True)
        super().__init__()
        self.worker.start()

    def emit(self, record):
        # Arguments, formatted messages and tracebacks can contain OBS or project data.
        level = {logging.CRITICAL: "fatal", logging.ERROR: "error", logging.WARNING: "warning",
                 logging.INFO: "info", logging.DEBUG: "debug"}.get(record.levelno, "info")
        failure = record.exc_info[0] if record.exc_info else None
        event = {
            "level": level,
            "source": record.name,
            "operation": record.operation if hasattr(record, "operation") else record.funcName,
            "errorType": failure.__name__ if failure else None,
        }
        elapsed_ms = getattr(record, "elapsed_ms", None)
        if type(elapsed_ms) in (int, float) and math.isfinite(elapsed_ms) and elapsed_ms >= 0:
            event["elapsedMs"] = elapsed_ms
        if self.finished.is_set():
            return
        try:
            self.pending.put_nowait(event)
        except queue.Full:
            return

    def _write(self):
        try:
            with self.process.stdin as stream:
                while not self.finished.is_set() or not self.pending.empty():
                    try:
                        event = self.pending.get(timeout=0.1)
                    except queue.Empty:
                        if self.process.poll() is not None:
                            break
                        continue
                    stream.write(json.dumps(event) + "\n")
                    stream.flush()
        except OSError:
            if not self.finished.is_set():
                print("Studio Controls: the Serilog pipe stopped accepting events.", file=sys.stderr)
        finally:
            self.finished.set()

    def close(self):
        if self._closed:
            return
        super().close()
        self.finished.set()
        self.worker.join(timeout=1)
        try:
            self.process.wait(timeout=0.5)
        except subprocess.TimeoutExpired:
            self.process.kill()
            self.process.wait()


def get_logger(module_name: str) -> logging.Logger:
    return logging.getLogger(f"{LOGGER_NAME}.{module_name}")


def default_state_directory() -> Path:
    state_home = os.environ.get("XDG_STATE_HOME")
    base = (
        Path(state_home)
        if state_home and Path(state_home).is_absolute()
        else Path.home() / ".local" / "state"
    )
    return base / "umberto-lab"


class Diagnostics:
    """Keep the crash file alive for faulthandler and restore hooks on close."""

    def __init__(self, directory: Path):
        self.directory = directory.absolute()
        self.log_file = self.directory / "panel.log"
        self.crash_file = self.directory / "crash.log"
        self.previous_log_directory = os.environ.get("STUDIO_LOG_DIRECTORY")
        self.logger = logging.getLogger(LOGGER_NAME)
        self.handler: logging.Handler | None = None
        self.crash_stream: TextIO | None = None
        self.previous_sys_hook = sys.excepthook
        self.previous_thread_hook = threading.excepthook
        self.closed = False

    def record_uncaught(self, kind, error, traceback):
        if issubclass(kind, (KeyboardInterrupt, SystemExit)):
            self.previous_sys_hook(kind, error, traceback)
            return
        self.logger.critical("Unhandled application exception", exc_info=(kind, error, traceback),
                             extra={"operation": "process.unhandled"})

    def record_thread_exception(self, args):
        if args.exc_type is SystemExit:
            return
        self.logger.critical(
            "Unhandled worker exception",
            exc_info=(args.exc_type, args.exc_value, args.exc_traceback),
            extra={"operation": "worker.unhandled"},
        )

    def close(self):
        global _active
        if self.closed:
            return
        self.closed = True
        if sys.excepthook == self.record_uncaught:
            sys.excepthook = self.previous_sys_hook
        if threading.excepthook == self.record_thread_exception:
            threading.excepthook = self.previous_thread_hook
        if self.crash_stream:
            faulthandler.disable()
            self.crash_stream.close()
        if self.handler:
            self.logger.removeHandler(self.handler)
            self.handler.close()
        if self.previous_log_directory is None:
            os.environ.pop("STUDIO_LOG_DIRECTORY", None)
        else:
            os.environ["STUDIO_LOG_DIRECTORY"] = self.previous_log_directory
        if _active is self:
            _active = None


def _open_crash_file(path: Path) -> TextIO:
    # A fatal crash normally writes once. On each launch retain just one previous
    # report, limited to its final MiB, rather than accumulating crash files.
    if path.exists() and path.stat().st_size:
        with path.open("rb") as previous:
            previous.seek(max(0, path.stat().st_size - MAX_CRASH_BYTES))
            tail = previous.read(MAX_CRASH_BYTES)
        backup = path.with_suffix(".log.1")
        backup.write_bytes(tail)
        backup.chmod(0o600)
    stream = path.open("w", encoding="utf-8")
    path.chmod(0o600)
    return stream


def configure_diagnostics(state_directory: Path | None = None) -> Diagnostics:
    """Start local diagnostics once. A log failure does not block the controls."""
    global _active
    if _active is not None:
        return _active
    diagnostics = Diagnostics(
        Path(state_directory) if state_directory else default_state_directory()
    )
    logger = diagnostics.logger
    logger.setLevel(logging.INFO)
    logger.propagate = False
    formatter = RedactingFormatter("%(asctime)s %(levelname)s %(name)s: %(message)s")
    try:
        diagnostics.directory.mkdir(parents=True, exist_ok=True, mode=0o700)
        os.environ["STUDIO_LOG_DIRECTORY"] = str(diagnostics.directory)
        serilog_file = diagnostics.directory / "panel-serilog.log"
        handler = SerilogHandler(serilog_file)
        diagnostics.log_file = serilog_file
    except (BridgeError, OSError):
        try:
            handler = RotatingFileHandler(
                diagnostics.log_file, maxBytes=MAX_LOG_BYTES,
                backupCount=LOG_BACKUPS, encoding="utf-8",
            )
            diagnostics.log_file.chmod(0o600)
        except OSError:
            handler = logging.StreamHandler()
        handler.setFormatter(formatter)
    logger.addHandler(handler)
    diagnostics.handler = handler
    try:
        diagnostics.crash_stream = _open_crash_file(diagnostics.crash_file)
        faulthandler.enable(file=diagnostics.crash_stream, all_threads=True)
    except (OSError, RuntimeError):
        if diagnostics.crash_stream:
            diagnostics.crash_stream.close()
            diagnostics.crash_stream = None
        logger.warning("Native crash capture unavailable; application logging remains active")
    sys.excepthook = diagnostics.record_uncaught
    threading.excepthook = diagnostics.record_thread_exception
    _active = diagnostics
    logger.info("Control panel started; Python %s", platform.python_version(), extra={"operation": "startup"})
    return diagnostics


def export_diagnostics(destination: Path, state_directory: Path | None = None) -> Path:
    """Export only our bounded, redacted logs; exclude OBS config and media.

    The destination must be chosen by the user. Existing files are never replaced.
    No upload or network access is performed.
    """
    directory = Path(state_directory) if state_directory else default_state_directory()
    destination = Path(destination)
    names = [
        "panel.log",
        *(f"panel.log.{i}" for i in range(1, LOG_BACKUPS + 1)),
        "crash.log",
        "crash.log.1",
    ]
    if directory.is_dir():
        names.extend(sorted(file.name for file in directory.iterdir() if _SERILOG_FILE.fullmatch(file.name)))
    with zipfile.ZipFile(destination, "x", compression=zipfile.ZIP_DEFLATED) as archive:
        for name in names:
            source = directory / name
            if not source.is_file() or source.is_symlink():
                continue
            with source.open("rb") as stream:
                stream.seek(max(0, source.stat().st_size - MAX_LOG_BYTES))
                content = stream.read(MAX_LOG_BYTES).decode("utf-8", errors="replace")
            archive.writestr(name, redact(content))
        metadata = {
            "application": "Umberto's Lab Controls",
            "python": platform.python_version(),
            "system": platform.system(),
            "architecture": platform.machine(),
            "contains": "Application logs only; no OBS configuration, credentials or media",
        }
        archive.writestr("diagnostics.json", json.dumps(metadata, indent=2) + "\n")
    destination.chmod(0o600)
    return destination


def _close_at_exit():
    if _active:
        _active.close()


atexit.register(_close_at_exit)
