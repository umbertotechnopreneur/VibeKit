from pathlib import Path
import json
import os
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

import diagnostics


class DiagnosticsTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.directory = Path(self.temporary.name)
        self.native_capture = patch.multiple(
            diagnostics.faulthandler, enable=lambda **_: None, disable=lambda: None
        )
        self.native_capture.start()
        self.session = None

    def tearDown(self):
        if self.session:
            self.session.close()
        self.native_capture.stop()
        self.temporary.cleanup()

    def start(self):
        with patch.object(diagnostics, "host_command", side_effect=diagnostics.BridgeError("No host")):
            self.session = diagnostics.configure_diagnostics(self.directory)
        return self.session

    def test_serilog_receives_metadata_without_passwords_or_user_values(self):
        worker = (
            "from pathlib import Path; import sys; "
            "Path(sys.argv[2]).write_text(sys.stdin.read(), encoding='utf-8')"
        )
        previous_directory = os.environ.get("STUDIO_LOG_DIRECTORY")
        command = [sys.executable, "-c", worker]
        with patch.object(diagnostics, "host_command", return_value=command):
            self.session = diagnostics.configure_diagnostics(self.directory)
        self.assertEqual(os.environ["STUDIO_LOG_DIRECTORY"], str(self.directory))
        try:
            raise RuntimeError("synthetic private password")
        except RuntimeError:
            diagnostics.get_logger("test").exception("Project: synthetic private user data",
                                                     extra={"operation": "obs.connect"})
        self.session.close()
        self.assertEqual(os.environ.get("STUDIO_LOG_DIRECTORY"), previous_directory)
        events = [json.loads(line) for line in self.session.log_file.read_text().splitlines()]
        self.assertIn({"level": "error", "source": "umberto_lab.test",
                       "operation": "obs.connect", "errorType": "RuntimeError"}, events)
        self.assertNotIn("synthetic private", self.session.log_file.read_text())

    def test_serilog_host_writes_both_logs_without_leaking_payloads(self):
        try:
            command = diagnostics.host_command()
        except diagnostics.BridgeError:
            self.skipTest("Build the shared host to check real Serilog forwarding")
        self.session = diagnostics.configure_diagnostics(self.directory)
        try:
            raise RuntimeError("synthetic private exception")
        except RuntimeError:
            diagnostics.get_logger("test").exception("synthetic private payload", extra={
                "operation": "obs.connect.failed",
                "elapsed_ms": 7.5,
            })
        request = json.dumps({"id": 1, "command": "snapshot", "args": {}}) + "\n"
        core = subprocess.run(command, input=request, text=True, encoding="utf-8",
                              capture_output=True, check=True, timeout=10)
        self.assertEqual(json.loads(core.stdout)["id"], 1)
        self.session.close()

        gtk = self.session.log_file.read_text(encoding="utf-8")
        self.assertIn("obs.connect.failed", gtk)
        self.assertIn("RuntimeError", gtk)
        self.assertIn("7.5", gtk)
        self.assertNotIn("synthetic private", gtk)
        core_log = (self.directory / "host.log").read_text(encoding="utf-8")
        self.assertIn("startup", core_log)
        self.assertIn("shutdown", core_log)

    def test_export_includes_only_recognized_serilog_files(self):
        for filename in ("panel-serilog.log", "panel-serilog_001.log", "host.log", "host_001.log",
                         "host-settings.log", "config.json"):
            (self.directory / filename).write_text("log")
        destination = self.directory / "report.zip"
        diagnostics.export_diagnostics(destination, self.directory)
        with zipfile.ZipFile(destination) as archive:
            self.assertEqual(set(archive.namelist()), {"diagnostics.json", "panel-serilog.log",
                                                       "panel-serilog_001.log", "host.log", "host_001.log"})

    def test_exception_keeps_stack_and_redacts_credentials(self):
        self.start()
        try:
            raise RuntimeError('server_password="private word" token=abc123')
        except RuntimeError:
            diagnostics.get_logger("test").exception("OBS operation failed: SetCurrentProgramScene")
        text = (self.directory / "panel.log").read_text()
        self.assertIn("Traceback", text)
        self.assertIn("RuntimeError", text)
        self.assertIn("SetCurrentProgramScene", text)
        self.assertNotIn("private word", text)
        self.assertNotIn("abc123", text)

    def test_credential_redaction_covers_authorization_and_signed_urls(self):
        original = "Authorization: Bearer secret-token https://user:pass@example.org/v?sig=signed-value&other=1"
        redacted = diagnostics.redact(original)
        for secret in ["secret-token", "user:pass", "signed-value"]:
            self.assertNotIn(secret, redacted)
        self.assertIn("example.org/v", redacted)

    def test_log_rotation_limits_retained_files(self):
        with patch.object(diagnostics, "MAX_LOG_BYTES", 256):
            session = self.start()
        for index in range(20):
            session.logger.info("Diagnostic event %d %s", index, "x" * 100)
        paths = list(self.directory.glob("panel.log*"))
        self.assertLessEqual(len(paths), diagnostics.LOG_BACKUPS + 1)
        self.assertTrue((self.directory / "panel.log.1").exists())

    def test_close_restores_exception_hook_and_is_idempotent(self):
        previous = sys.excepthook
        session = self.start()
        self.assertEqual(sys.excepthook, session.record_uncaught)
        self.assertIs(diagnostics.configure_diagnostics(self.directory), session)
        session.close()
        session.close()
        self.assertIs(sys.excepthook, previous)

    def test_previous_native_crash_is_preserved_and_bounded(self):
        (self.directory / "crash.log").write_text("a" * 100 + "last frame")
        with patch.object(diagnostics, "MAX_CRASH_BYTES", 24):
            self.start()
        backup = self.directory / "crash.log.1"
        self.assertEqual(backup.stat().st_size, 24)
        self.assertTrue(backup.read_text().endswith("last frame"))
        self.assertEqual((self.directory / "crash.log").stat().st_size, 0)

    def test_export_excludes_configuration_and_refuses_overwrite(self):
        self.start()
        (self.directory / "config.json").write_text('{"password":"do-not-export"}')
        diagnostics.get_logger("test").warning("password=hidden")
        destination = self.directory / "report.zip"
        diagnostics.export_diagnostics(destination, self.directory)
        with zipfile.ZipFile(destination) as archive:
            self.assertNotIn("config.json", archive.namelist())
            text = archive.read("panel.log").decode()
            self.assertNotIn("hidden", text)
            self.assertIn("diagnostics.json", archive.namelist())
        with self.assertRaises(FileExistsError):
            diagnostics.export_diagnostics(destination, self.directory)

    def test_sys_exception_hook_records_the_exception(self):
        session = self.start()
        try:
            raise ValueError("Invalid state")
        except ValueError:
            session.record_uncaught(*sys.exc_info())
        self.assertIn("Unhandled application exception", session.log_file.read_text())


if __name__ == "__main__":
    unittest.main()
