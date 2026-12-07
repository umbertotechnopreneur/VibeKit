"""Run changed effects' models and GTK checks against the suite's existing Debian payloads."""
import argparse
import json
from pathlib import Path
import subprocess
import tempfile

REPO = Path(__file__).resolve().parents[3]
FAMILY = REPO / "Widgets/Nostalgia"


def run(*command):
    """Stop this consolidated job immediately when a selected check fails."""
    subprocess.run([str(part) for part in command], check=True, cwd=REPO)


def check(selected, packages):
    """Keep existing model/native/GTK coverage without invoking another package build."""
    if "desktop-ripple" in selected:
        run("dotnet", "run", "--project", FAMILY / "WaterRipple/tests/PipelineChecks.csproj",
            "--configuration", "Debug", "-p:NuGetAudit=false")
        for name in ("pipeline", "diagnostics", "recovery", "frame-pacing"):
            run("node", FAMILY / f"WaterRipple/tests/{name}-checks.mjs")
    if "vignette" in selected:
        run("node", FAMILY / "Vignette/Tests/gradient-checks.mjs")
    if "retro-terminal" in selected:
        for name in ("guard", "customization", "capture-plan", "pipeline"):
            run("node", FAMILY / f"RetroTerminal/tests/{name}-checks.mjs")
        with tempfile.TemporaryDirectory() as scratch:
            for name in ("settings", "persistence"):
                executable = Path(scratch) / name
                run("c++", "-std=c++20", "-Wall", "-Wextra", "-Werror", "-pedantic",
                    FAMILY / f"RetroTerminal/Windows/tests/{name}-checks.cpp", "-o", executable)
                run(executable)
    for project, product, package, uuid in (
        ("desktop-ripple", "WaterRipple", "ripple", "ripple@vibeware.local"),
        ("retro-terminal", "RetroTerminal", "retro-terminal", "retro-terminal@vibeware.local"),
    ):
        if project not in selected:
            continue
        matches = list(packages.glob(f"vibeware-{package}_*.deb"))
        if len(matches) != 1:
            raise ValueError(f"Expected the already-built {product} Debian package.")
        with tempfile.TemporaryDirectory() as scratch:
            run("dpkg-deb", "--extract", matches[0], scratch)
            extension = Path(scratch) / "usr/share/gnome-shell/extensions" / uuid
            for name in ("gtk", "library"):
                run("python3", "scripts/ci/run_isolated_gtk.py", "--", "gjs", "-m",
                    FAMILY / f"{product}/tests/{name}-checks.js", extension)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--projects", required=True)
    parser.add_argument("--packages", required=True, type=Path)
    args = parser.parse_args()
    check(set(json.loads(args.projects)), args.packages.resolve())
