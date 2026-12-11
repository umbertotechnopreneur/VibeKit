#!/usr/bin/env python3
"""Build a reproducible, uninstalled Debian package using only project-owned files."""

import argparse
import hashlib
import math
import os
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import tomllib
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from build_core_host import publish as publish_host

PROJECT_ROOT = Path(__file__).resolve().parents[1]
VERSION = tomllib.loads((PROJECT_ROOT / "Linux/pyproject.toml").read_text(encoding="utf-8"))["project"]["version"]
PACKAGE = "studio-controls"
PREFIX = Path("usr/lib/studio-controls")
ASSET_NAMES = (
    "Sfondo-Hardware-Demo.png",
    "Cornice-Software.png",
    "Cornice-Tavolo.png",
    "Firma.png",
    "Attesa-Tavolo.png",
    "Vignette.png",
    "OBS-logo.png",
    "OBS-COPYING.txt",
    "VibeWare-logo.png",
    "icons/hicolor/256x256/apps/biz.vibeware.StudioControls.png",
    "CRT-test.mp4",
    "Lab-intro.wav",
    "TimerSignals/green.png",
    "TimerSignals/amber.png",
    "TimerSignals/red.png",
    "TimerSignals/off.png",
    "CREDITS.txt",
    "Intro-card.png",
    "Thank-you-card.png",
    "Chapter-card.png",
    "Privacy-card.png",
    "Compare-frame.png",
    "CRT-overlay.png",
)
RUNTIME_FILES = (
    "camera_controls.py",
    "localization.py",
    "gtk_localization.py",
    "configure_lab.py",
    "controlli-brio.py",
    "diagnostics.py",
    "memory_watchdog.py",
    "modal_dialog.py",
    "lab_catalog.py",
    "lab_titles.py",
    "studio_bridge.py",
    "panel_theme.py",
    "presenter_timer.py",
    "screen_framing.py",
    "studio_paths.py",
    "subtitle_panel.py",
    "subtitle_jobs.py",
    "studio_deck.py",
    "subtitle_speech.py",
    "voice_sample.py",
    "workflow_dialogs.py",
    "workflow_panel.py",
    "workflow_widgets.py",
    "workflows.py",
    "window_placement.py",
)
DEPENDENCIES = (
    "dotnet-runtime-10.0",
    "python3 (>= 3.11)",
    "python3-venv",
    "python3-gi",
    "python3-pil (>= 10)",
    "gir1.2-gtk-4.0",
    "fonts-dejavu-core",
    "libx11-6",
    "libgomp1",
    "libstdc++6",
    "tar",
    "zstd",
)
DESKTOP_ENTRY = """[Desktop Entry]
Type=Application
Name=Studio Controls
Comment=Native controls for local OBS Studio scenes and recording
Exec=studio-controls
Icon=biz.vibeware.StudioControls
Terminal=false
Categories=AudioVideo;Video;
StartupNotify=true
StartupWMClass=biz.vibeware.StudioControls
"""


def _copy(source, destination):
    source, destination = Path(source), Path(destination)
    if source.is_symlink() or not source.is_file():
        raise ValueError("Package input must be a regular project file: " + str(source))
    destination.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, destination)
    destination.chmod(0o644)


def _write(path, content, executable=False):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8", newline="\n")
    path.chmod(0o755 if executable else 0o644)


def _launcher(script, x11=False):
    environment = "env PYTHONUTF8=1 GDK_BACKEND=x11 " if x11 else "env PYTHONUTF8=1 "
    return (
        f'#!/bin/sh\nexec {environment}/usr/bin/python3 -B /usr/lib/studio-controls/{script} "$@"\n'
    )


def _validate_metadata(version, epoch, maintainer):
    if len(version) > 64 or not re.fullmatch(r"[0-9][0-9A-Za-z]*(?:[.+~-][0-9A-Za-z]+)*", version):
        raise ValueError("Use a simple Debian version such as 0.3.1 or 0.3.1-1")
    if not isinstance(epoch, int) or epoch < 0 or epoch > 4_294_967_295:
        raise ValueError("Build epoch must be a nonnegative Unix timestamp below 2^32")
    if not maintainer.strip() or any(character in maintainer for character in "\r\n\x00"):
        raise ValueError("Maintainer must be one nonempty line")


def stage_package(
    destination, *, project=PROJECT_ROOT, version=VERSION, epoch=0, maintainer="Umberto Giacobbi"
):
    """Create a fresh package tree; never inspect or modify installed application data."""
    _validate_metadata(version, epoch, maintainer)
    project, destination = Path(project).resolve(), Path(destination)
    destination.mkdir(parents=True, exist_ok=False)
    application = destination / PREFIX
    for name in RUNTIME_FILES:
        _copy(project / "Linux" / name, application / "Linux" / name)
    publish_host(application / "CoreHost", project)
    for name in ASSET_NAMES:
        _copy(project / "Assets" / name, application / "Assets" / name)
    for platform in ("linux", "windows"):
        _copy(
            project / "Scenes" / f"studio-{platform}.json",
            application / "Scenes" / f"studio-{platform}.json",
        )
    for name in ("scene-catalog.json", "ui-translations.json"):
        _copy(project / "Shared" / name, application / "Shared" / name)
    for name in ("SubtitleTranslation.py", "subtitle-translation-linux.lock", "DubVoiceSetup.py", "DubRecording.py"):
        _copy(project / "Shared/scripts" / name, application / "Shared/scripts" / name)
    _copy(project / "scripts/prepare-scenes.py", application / "scripts/prepare-scenes.py")
    for name in ("LICENSE", "THIRD-PARTY-NOTICES.md"):
        _copy(project / name, application / name)
    documentation = destination / "usr/share/doc" / PACKAGE
    for name in ("README.md", "QUICK-START.txt", "VALIDATION.txt", "DEBIAN.md"):
        _copy(project / "Linux" / name, documentation / name)
    _copy(project / "THIRD-PARTY-NOTICES.md", documentation / "THIRD-PARTY-NOTICES.md")
    _copy(project / "Assets/CREDITS.txt", documentation / "CREDITS.txt")
    copyright_text = (
        (project / "LICENSE").read_text(encoding="utf-8")
        + "\nThird-party notices\n\n"
        + (project / "THIRD-PARTY-NOTICES.md").read_text(encoding="utf-8")
    )
    _write(documentation / "copyright", copyright_text)
    _write(
        destination / "usr/bin/studio-controls",
        _launcher("Linux/controlli-brio.py", x11=True),
        executable=True,
    )
    _write(
        destination / "usr/bin/studio-controls-prepare-scenes",
        _launcher("scripts/prepare-scenes.py"),
        executable=True,
    )
    _write(
        destination / "usr/share/applications/biz.vibeware.StudioControls.desktop", DESKTOP_ENTRY
    )
    _copy(
        project / "Assets/icons/hicolor/256x256/apps/biz.vibeware.StudioControls.png",
        destination / "usr/share/pixmaps/biz.vibeware.StudioControls.png",
    )
    installed_size = math.ceil(
        sum(path.stat().st_size for path in destination.rglob("*") if path.is_file()) / 1024
    )
    control = f"""Package: {PACKAGE}
Version: {version}
Section: video
Priority: optional
Architecture: all
Maintainer: {maintainer}
Installed-Size: {installed_size}
Depends: {", ".join(DEPENDENCIES)}
Recommends: x11-xserver-utils, xwayland, fonts-noto-cjk, libvulkan1
Suggests: obs-studio, ffmpeg, pulseaudio-utils
Homepage: https://github.com/umbertotechnopreneur/VibeKit
Description: native control desk for local OBS Studio demonstrations
 GTK controls for scenes, recording, camera framing, screen details, independent
 vignettes and locally rendered project cards. Connects only to local OBS.
 Installation does not start applications, access devices or modify OBS settings.
"""
    _write(destination / "DEBIAN/control", control)
    sums = []
    for path in sorted(destination.rglob("*")):
        if path.is_file() and "DEBIAN" not in path.relative_to(destination).parts:
            digest = hashlib.md5(path.read_bytes(), usedforsecurity=False).hexdigest()
            sums.append(f"{digest}  {path.relative_to(destination).as_posix()}")
    _write(destination / "DEBIAN/md5sums", "\n".join(sums) + "\n")
    # Fixed modes and mtimes avoid host umask, checkout timestamps and owner metadata.
    for path in sorted(destination.rglob("*"), reverse=True):
        if path.is_dir():
            path.chmod(0o755)
        if os.name != "nt":
            os.utime(path, (epoch, epoch), follow_symlinks=False)
    destination.chmod(0o755)
    os.utime(destination, (epoch, epoch))
    return destination


def build(
    *, project=PROJECT_ROOT, output_dir=None, version=VERSION, epoch=0, maintainer="Umberto Giacobbi", channel="local"
):
    _validate_metadata(version, epoch, maintainer)
    executable = shutil.which("dpkg-deb")
    if not executable and os.name != "nt":
        raise RuntimeError("Install the distribution's dpkg tools to build a .deb package")
    if channel not in ("local", "public"):
        raise ValueError("Choose a local or public channel")
    managed = Path(project).resolve() / "artifacts/installers" / channel / "linux-all"
    output_dir = Path(output_dir).absolute() if output_dir else managed
    retain = output_dir == managed
    if retain and output_dir.resolve() != output_dir:
        raise ValueError("Managed package output must not traverse symbolic links")
    output_dir.mkdir(parents=True, exist_ok=True)
    output = output_dir / f"{PACKAGE}_{version}_all.deb"
    if not retain and output.exists():
        raise FileExistsError("Package output already exists; choose a fresh output directory")
    # Portable output volumes may ignore Unix modes. dpkg needs a POSIX staging tree.
    with tempfile.TemporaryDirectory(prefix=".studio-deb-") as temporary:
        temporary = Path(temporary)
        stage_package(
            temporary / "package",
            project=project,
            version=version,
            epoch=epoch,
            maintainer=maintainer,
        )
        staged_deb = temporary / "package.deb"
        environment = dict(os.environ, SOURCE_DATE_EPOCH=str(epoch), LC_ALL="C", TZ="UTC")
        if os.name == "nt":
            from windows_deb_archive import pack

            pack(temporary / "package", staged_deb, epoch)
        else:
            subprocess.run(
                [
                    executable,
                    "--build",
                    "--root-owner-group",
                    "--uniform-compression",
                    "-Zxz",
                    "-z6",
                    "--threads-max=1",
                    str(temporary / "package"),
                    str(staged_deb),
                ],
                env=environment,
                check=True,
                timeout=120,
            )
        if not staged_deb.is_file() or not staged_deb.stat().st_size:
            raise RuntimeError("The Debian package is missing or empty")
        # Keep custom destinations exclusive. Only this project's canonical channel permits replacement.
        if not retain:
            target = output.open("xb")
            try:
                with target, staged_deb.open("rb") as source:
                    shutil.copyfileobj(source, target)
            except BaseException:
                output.unlink(missing_ok=True)
                raise
            return output

        with tempfile.TemporaryDirectory(prefix=".publish-", dir=output_dir) as publish:
            candidate = Path(publish) / output.name
            shutil.copy2(staged_deb, candidate)
            lock_fd = os.open(output_dir / ".publish.lock", os.O_RDWR | os.O_CREAT | getattr(os, "O_NOFOLLOW", 0), 0o600)
            with os.fdopen(lock_fd, "r+b") as lock:
                if os.name == "nt":
                    import msvcrt

                    msvcrt.locking(lock.fileno(), msvcrt.LK_LOCK, 1)
                else:
                    import fcntl

                    fcntl.flock(lock, fcntl.LOCK_EX)
                os.replace(candidate, output)
                for previous in output_dir.iterdir():
                    if (previous != output and re.fullmatch(r"studio-controls_[0-9][0-9A-Za-z.+~-]*_all\.deb", previous.name)
                            and stat.S_ISREG(previous.lstat().st_mode)):
                        previous.unlink()
    return output


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", default=VERSION)
    parser.add_argument("--output-dir", type=Path)
    parser.add_argument("--channel", choices=("local", "public"), default="local")
    parser.add_argument("--epoch", type=int, default=int(os.environ.get("SOURCE_DATE_EPOCH", "0")))
    parser.add_argument("--maintainer", default="Umberto Giacobbi")
    args = parser.parse_args()
    package = build(
        output_dir=args.output_dir,
        version=args.version,
        epoch=args.epoch,
        maintainer=args.maintainer,
        channel=args.channel,
    )
    print("Built (not installed):", package)


if __name__ == "__main__":
    main()
