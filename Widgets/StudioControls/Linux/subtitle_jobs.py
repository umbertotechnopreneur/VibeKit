"""Local, cancellable subtitle workers used by the GTK page."""

import json
import os
import runpy
import signal
import subprocess
import sys
import tempfile
import threading
from concurrent.futures import CancelledError
from functools import cache
from pathlib import Path

from studio_bridge import host_command
from subtitle_speech import SpeechError, publish

SPEECH = Path(__file__).with_name("subtitle_speech.py")
ARGOS = Path(__file__).resolve().parents[1] / "Shared/scripts/SubtitleTranslation.py"
DEFAULTS = {"hardware": "cpu", "language": "en", "translation": "codex", "targets": [],
            "format": "srt", "track": 1, "model": "", "ffmpeg": "", "engine": "",
            "ollama": "qwen2.5:7b", "last_recording": ""}


@cache
def _argos_readiness_check():
    return runpy.run_path(str(ARGOS))["is_linux_ready"]


def translation_tools_ready(directory, source, targets):
    check = _argos_readiness_check()
    return all(check(directory / "subtitle-translation", source, target) for target in targets)


class SubtitleJob:
    def __init__(self, directory, status, progress, published):
        self.translation_directory = directory / "subtitle-translation"
        self.status = status
        self.progress = progress
        self.published = published
        self.lock = threading.Lock()
        self.cancelled = threading.Event()
        self.process = None

    def cancel(self):
        self.cancelled.set()
        with self.lock:
            process = self.process
        if process is None or process.poll() is not None:
            return
        self._signal(process, signal.SIGTERM)
        timer = threading.Timer(3, self._signal, args=(process, signal.SIGKILL))
        timer.daemon = True
        timer.start()

    @staticmethod
    def _signal(process, sig):
        if process.poll() is None:
            try:
                os.killpg(process.pid, sig)
            except ProcessLookupError:
                pass

    def _run(self, command, error):
        with self.lock:
            if self.cancelled.is_set():
                raise CancelledError()
            self.process = process = subprocess.Popen(
                command, start_new_session=True, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL, text=True, encoding="utf-8", errors="replace",
            )
        result = {}
        try:
            with process:
                for line in process.stdout:
                    try:
                        packet = json.loads(line)
                    except ValueError:
                        continue
                    if isinstance(packet, dict):
                        if isinstance(packet.get("progress"), (float, int)):
                            self.progress(packet["progress"])
                        else:
                            result = packet
            if self.cancelled.is_set():
                raise CancelledError()
            if process.returncode or result.get("ok") is False:
                raise ValueError(result.get("error") or error)
            return result
        finally:
            with self.lock:
                self.process = None

    def run(self, install, media, prefs):
        mode = prefs["translation"]
        source = prefs["language"]
        targets = [] if mode == "codex" else list(prefs["targets"])
        if targets and source == "auto":
            raise ValueError("Choose the spoken language to enable translations.")
        speech = [sys.executable, "-B", str(SPEECH), "install" if install else "extract",
                  "--hardware", prefs["hardware"]]
        if prefs["hardware"] == "custom":
            for key in ("engine", "model", "ffmpeg"):
                if prefs[key]:
                    speech.extend(["--" + key, prefs[key]])
        argos = [sys.executable, "-B", str(ARGOS)]
        if install:
            if prefs["hardware"] != "custom":
                self.status("Installing speech recognition tools…")
                if not self._run(speech, "Could not install the subtitle tools.").get("ready"):
                    raise ValueError("Could not install the subtitle tools.")
            if targets:
                self.status("Installing translation tools and models…")
                command = (
                    [*host_command(), "--subtitle-ollama", "prepare", prefs["ollama"]]
                    if mode == "ollama" else
                    [*argos, "linux-install", str(self.translation_directory), source, *targets]
                )
                self._run(command, "Could not install the subtitle tools.")
            return

        self.status("Transcribing…")
        format_name = "srt" if mode == "codex" or targets else prefs["format"]
        response = self._run(
            [*speech, "--input", media, "--language", source, "--format", format_name, "--track", str(prefs["track"])],
            "Could not generate subtitles.",
        )
        original = Path(response["path"])
        self.published("Original", source, str(original))
        for target in targets:
            self.status("Translating subtitles…")
            if mode == "ollama":
                output = self._run(
                    [*host_command(), "--subtitle-ollama", "translate", str(original), source, target, prefs["ollama"]],
                    "Could not generate subtitles.",
                )["path"]
            else:
                with tempfile.TemporaryDirectory(dir=original.parent) as staging:
                    draft = Path(staging) / "translation.srt"
                    self._run([*argos, "linux-translate", str(self.translation_directory), source, target,
                               str(original), str(draft)], "Download and install the models for the selected translation languages.")
                    if self.cancelled.is_set():
                        raise CancelledError()
                    try:
                        output = publish(draft, Path(media), target, "srt")
                    except SpeechError as error:
                        raise ValueError(str(error)) from error
            self.published("Translation", target, str(output))
