#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
"""Exercise the real Retro Sound expiry methods without starting GTK or audio."""
import ast
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest


class Notice:
    @classmethod
    def new(cls, title):
        notice = cls()
        notice.title = title
        return notice

    def set_body(self, body):
        self.body = body


class BetaExpiryChecks(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        path = Path(__file__).resolve().parents[1] / "Linux" / "main.py"
        tree = ast.parse(path.read_text(encoding="utf-8"), filename=str(path))
        app = next(node for node in tree.body if isinstance(node, ast.ClassDef) and node.name == "App")
        names = {"do_startup", "do_command_line", "check_beta", "beta_expired"}
        methods = [node for node in app.body if isinstance(node, ast.FunctionDef) and node.name in names]
        if {node.name for node in methods} != names:
            raise AssertionError("Retro Sound expiry entry points changed")
        isolated = ast.ClassDef(name="ExpiryApp", bases=[], keywords=[], body=methods, decorator_list=[])
        module = ast.fix_missing_locations(ast.Module(body=[isolated], type_ignores=[]))
        cls.namespace = {
            "Gtk": SimpleNamespace(Application=SimpleNamespace(do_startup=lambda _self: None)),
            "GLib": SimpleNamespace(SOURCE_CONTINUE=True, SOURCE_REMOVE=False,
                                    timeout_add_seconds=lambda interval, _callback: 1 if interval == 15 else 0),
            "Gio": SimpleNamespace(Notification=Notice),
            "UPDATE_PAGE": "https://github.com/umbertotechnopreneur/VibeKit/releases?q=nostalgia",
            "time": SimpleNamespace(time=lambda: 1000),
        }
        exec(compile(module, str(path), "exec"), cls.namespace)

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.namespace["ROOT"] = Path(self.tmp.name)
        self.app = self.namespace["ExpiryApp"]()
        self.notices = []
        self.quit_count = 0
        self.app.send_notification = lambda _id, notice: self.notices.append(notice)
        self.app.quit = self.quit

    def quit(self):
        self.quit_count += 1

    def test_missing_invalid_or_expired_prevents_startup(self):
        values = [None, b"", b"invalid", b"+2000", b"2_000", b"9007199254740992",
                  b"\xff", b"999", b"1000"]
        expiry_file = self.namespace["ROOT"] / "beta-expiry"
        for value in values:
            with self.subTest(value=value):
                expiry_file.unlink(missing_ok=True)
                if value is not None:
                    expiry_file.write_bytes(value)
                self.notices.clear()
                self.quit_count = 0
                self.app.do_startup()
                self.assertEqual(self.app.do_command_line(None), 1)
                self.assertEqual(self.quit_count, 1)
                self.assertIn("https://github.com/", self.notices[0].body)

    def test_valid_deadline_expires_while_running(self):
        (self.namespace["ROOT"] / "beta-expiry").write_text(" 2000\n", encoding="ascii")
        self.app.do_startup()
        self.assertEqual(self.app.beta_deadline, 2000)
        self.assertTrue(self.app.check_beta())
        self.assertEqual(self.quit_count, 0)
        self.namespace["time"].time = lambda: 2000
        try:
            self.assertFalse(self.app.check_beta())
            self.assertEqual(self.quit_count, 1)
            self.assertIn("https://github.com/", self.notices[0].body)
        finally:
            self.namespace["time"].time = lambda: 1000


if __name__ == "__main__":
    unittest.main()
