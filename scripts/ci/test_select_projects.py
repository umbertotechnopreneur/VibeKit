"""Exercise change selection with real multi-commit and rename Git diffs."""

import os
from pathlib import Path
import subprocess
import tempfile
import unittest

from select_projects import NOSTALGIA, SelectionError, changed_projects, select_paths


class ProjectSelectionTests(unittest.TestCase):
    def test_app_isolation_and_shared_changes(self):
        self.assertEqual(select_paths(["Apps/WorkTrail/WorkTrail/MainWindow.cs"]), ["worktrail"])
        self.assertEqual(select_paths(["Apps/ThermalRight Panel/src/file.cs"]), ["thermalright"])
        self.assertEqual(select_paths(["README.md", "docs/project-imports.md"]), [])
        self.assertEqual(select_paths([".github/workflows/ci-helpme.yml"]), ["helpme"])
        self.assertEqual(select_paths([".github/workflows/helpme-store-msix.yml"]), ["helpme"])
        self.assertEqual(select_paths(["scripts/powershell/Common.ps1"]), [])
        self.assertEqual(select_paths(["Widgets/Nostalgia/WaterRipple/README.md"]), [])
        self.assertEqual(select_paths(["Widgets/Nostalgia/WaterRipple/Linux/extension.js"]), ["desktop-ripple"])
        self.assertEqual(select_paths(["Widgets/OpenAI/Shared/Analytics.cs"]), ["openai-usage"])
        self.assertEqual(select_paths(["Widgets/Nostalgia/RetroTerminal/Linux/extension/retro-terminal@vibeware.local/persistence.js"]), ["retro-terminal"])
        self.assertEqual(select_paths(["Widgets/Nostalgia/RetroTerminal/Windows/RetroEngine.cpp"]), ["retro-terminal"])
        self.assertEqual(select_paths(["Widgets/Shared/WidgetAbout.cs"]), ["openai-usage", *NOSTALGIA])

    def test_shared_build_inputs_only_check_declared_consumers(self):
        self.assertEqual(select_paths(["scripts/ci/create-app-msi.py"]),
                         ["helpme", "voiceducker", "worktrail"])
        self.assertEqual(select_paths(["scripts/ci/run_isolated_gtk.py"]), ["openai-usage", *NOSTALGIA])
        self.assertEqual(select_paths(["Widgets/Shared/LennaConsole.cs"]),
                         ["helpme", "thermalright", "studio-controls", "reporadar"])
        for path in ("Widgets/Shared/new.h", "scripts/new.py", ".github/actions/new/action.yml"):
            with self.subTest(path=path), self.assertRaisesRegex(SelectionError, "Declare the consumers"):
                select_paths([path])

    def test_nostalgia_routes_and_external_consumers(self):
        for project, path in NOSTALGIA.items():
            self.assertEqual(select_paths([path + "Windows/Studio.cs"]), [project])
        for path in ("Widgets/Nostalgia/Shared/Windows/EffectStudioTheme.xaml",
                     "Widgets/Nostalgia/build/Build-Windows.ps1"):
            self.assertEqual(select_paths([path]), list(NOSTALGIA))
        self.assertEqual(select_paths(["Widgets/Shared/WidgetTrayMenu.cs"]), [*NOSTALGIA, "studio-controls"])
        for workflow in ("ci-nostalgia-suite.yml", "nostalgia-beta.yml"):
            self.assertEqual(select_paths([".github/workflows/" + workflow]), list(NOSTALGIA))
        self.assertEqual(select_paths(["Widgets/Nostalgia/RetroTerminal/Windows/Renderer.cpp"]),
                         ["retro-terminal", "crt-degauss"])
        self.assertEqual(select_paths(["Widgets/Shared/MonitorEffects.h"]),
                         ["desktop-ripple", "retro-terminal", "crt-degauss"])
        self.assertEqual(select_paths([".github/workflows/widget-releases.yml"]), ["openai-usage"])

    def test_vignette_isolated_selection(self):
        self.assertEqual(select_paths(["Widgets/Nostalgia/Vignette/Tests/gradient-checks.mjs"]), ["vignette"])

    def test_studio_controls_isolated_selection(self):
        self.assertEqual(select_paths(["Apps/StudioControls/Windows/MainWindow.cs"]), ["studio-controls"])
        self.assertEqual(select_paths(["Apps/StudioControls/Linux/controlli-brio.py"]), ["studio-controls"])
        self.assertEqual(select_paths([".github/workflows/ci-studio-controls.yml"]), ["studio-controls"])

    def test_studio_controls_shared_tray_files(self):
        for name in ("WidgetTrayIcon.cs", "WidgetTrayMenu.cs", "DesktopEffectStop.cs"):
            with self.subTest(name=name):
                self.assertIn("studio-controls", select_paths([f"Widgets/Shared/{name}"]))

    def test_complete_push_and_cross_app_move(self):
        original = Path.cwd()
        with tempfile.TemporaryDirectory(prefix="vibekit-diff-") as directory:
            try:
                os.chdir(directory)

                def git(*args):
                    return subprocess.check_output(["git", *args], stderr=subprocess.DEVNULL, text=True).strip()

                def commit(path):
                    file = Path(path)
                    file.parent.mkdir(parents=True, exist_ok=True)
                    file.write_text("source\n")
                    git("add", ".")
                    git("-c", "user.name=CI", "-c", "user.email=ci@example.test", "commit", "-qm", "change")
                    return git("rev-parse", "HEAD")

                git("init", "-q")
                base = commit("README.md")
                commit("Apps/HelpMe/source.cs")
                head = commit("Apps/WorkTrail/source.cs")
                self.assertEqual(changed_projects(base, head, "push"), ["helpme", "worktrail"])
                Path("Apps/VoiceDucker").mkdir()
                git("mv", "Apps/WorkTrail/source.cs", "Apps/VoiceDucker/source.cs")
                git("-c", "user.name=CI", "-c", "user.email=ci@example.test", "commit", "-qm", "move")
                moved = git("rev-parse", "HEAD")
                self.assertEqual(changed_projects(head, moved, "push"), ["voiceducker", "worktrail"])
                with self.assertRaisesRegex(SelectionError, "requires a Git base"):
                    changed_projects("0" * 40, "HEAD", "push")
                commit("Widgets/Nostalgia/Vignette/Windows/source.cpp")
                self.assertEqual(changed_projects(moved, "HEAD", "pull_request"), ["vignette"])
                with self.assertRaisesRegex(SelectionError, "Cannot resolve Git comparison"):
                    changed_projects("missing-base", "HEAD", "push")
                workflow_path = ".github/workflows/ci-voiceducker.yml"
                workflow_base = commit(workflow_path)
                workflow = Path(workflow_path)
                workflow.write_text("source\n          retention-days: 7\n")
                git("commit", "-qam", "artifact expiry")
                self.assertEqual(changed_projects(workflow_base, "HEAD", "pull_request"), [])
                expiry_only = git("rev-parse", "HEAD")
                workflow.write_text("other source\n          retention-days: 2\n")
                git("commit", "-qam", "workflow logic")
                self.assertEqual(changed_projects(expiry_only, "HEAD", "push"), ["voiceducker"])
            finally:
                os.chdir(original)


if __name__ == "__main__":
    unittest.main()
