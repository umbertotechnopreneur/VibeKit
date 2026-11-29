"""Build each Debian package in its own run and publish completed files atomically."""
from contextlib import contextmanager
import fcntl
import os
from pathlib import Path
import re
import shutil
import stat
import tempfile
import time

FAMILY = Path(__file__).resolve().parents[1]

def stamp_beta(directory):
    """Expire fourteen days after this package is built, in UTC epoch seconds."""
    (directory / "beta-expiry").write_text(f"{int(time.time()) + 14 * 24 * 60 * 60}\n", encoding="ascii")


def copy_extension_components(extension, *, panel=False, capture=False, monitors=False):
    """Ship only the modules this independent extension needs, including transitive imports."""
    modules = ["beta-expiry.js", "effect-stop.js", "shell-effects.js", "shell-pressure.js", "monitor-selection.js",
               "ui/metadata.js", "ui/about.js", "ui/about-content.json", "ui/close-choice.js", "ui/preferences-layout.js",
               "ui/beta-preferences.js"]
    if panel:
        modules.extend(("panel-endpoint.js", "ui/product-panel.js"))
    if capture:
        modules.append("capture-pass.js")
    if monitors:
        modules.append("monitor-settings.js")
    for module in modules:
        target = extension / "shared" / module
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(FAMILY / "Shared/Linux" / module, target)
    for name in ("VibeWare.png", "VibeWare-LICENSE.txt"):
        shutil.copy2(FAMILY / "Shared/Assets" / name, extension / name)
    stamp_beta(extension)


@contextmanager
def package_workspace(product, architecture, output, filenames):
    """Keep incomplete builds private and support an output directory on another filesystem."""
    channel = os.environ.get("NOSTALGIA_CHANNEL", "local")
    if channel not in ("local", "public"):
        raise ValueError("NOSTALGIA_CHANNEL must be local or public")
    root = (FAMILY / Path(os.environ.get("NOSTALGIA_ARTIFACTS") or "artifacts").expanduser()).resolve()
    managed = root / "packages" / channel / "linux" / architecture / product
    destination = Path(output).absolute() if output else managed
    retain = destination == managed and root == FAMILY / "artifacts"
    if retain and destination.resolve() != destination:
        raise ValueError("Managed package output must not traverse symbolic links")
    stages = root / "stage"
    stages.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="build-", dir=stages) as run:
        work = Path(run) / "linux" / architecture / product
        payload, results = work / "package", work / "results"
        payload.mkdir(parents=True)
        results.mkdir()
        scratch = work / "tmp"
        scratch.mkdir()
        previous_tmp = os.environ.get("TMPDIR")
        os.environ["TMPDIR"] = str(scratch)
        try:
            yield payload, results
        finally:
            if previous_tmp is None:
                del os.environ["TMPDIR"]
            else:
                os.environ["TMPDIR"] = previous_tmp
        built_files = [results / name for name in filenames]
        for built in built_files:
            if not built.is_file() or built.stat().st_size == 0:
                raise RuntimeError(f"Build did not produce {built.name} for {product}")
        destination.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix=".publish-", dir=destination) as publish:
            for built in built_files:
                shutil.copy2(built, Path(publish) / built.name)

            lock_fd = os.open(destination / ".publish.lock", os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW, 0o600)
            with os.fdopen(lock_fd, "rb") as lock:
                fcntl.flock(lock, fcntl.LOCK_EX)
                for built in built_files:
                    final = destination / built.name
                    os.replace(Path(publish) / built.name, final)
                    print(final)
                if retain:
                    deb = next(name for name in filenames if name.endswith(".deb"))
                    package = re.escape(deb.split("_", 1)[0])
                    pattern = re.compile(rf"{package}_[0-9][0-9A-Za-z.+~-]*_{re.escape(architecture)}\.deb")
                    for previous in destination.iterdir():
                        if (previous.name not in filenames and pattern.fullmatch(previous.name)
                                and stat.S_ISREG(previous.lstat().st_mode)):
                            previous.unlink()
