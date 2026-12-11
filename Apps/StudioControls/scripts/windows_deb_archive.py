"""Write Debian 2.0 archives from the normal source-staged tree on a Windows build host."""

import shutil
import tarfile
from pathlib import Path


def pack(tree, output, epoch):
    work = output.parent
    for control in (True, False):
        name = "control" if control else "data"
        root = tree / "DEBIAN" if control else tree
        with tarfile.open(work / (name + ".tar.xz"), "w:xz", preset=6) as tar:
            for file in sorted(root.rglob("*")):
                relative = file.relative_to(root)
                if not control and relative.parts[0] == "DEBIAN":
                    continue
                info = tarfile.TarInfo("./" + relative.as_posix())
                info.mtime = epoch
                info.uname = info.gname = "root"
                if file.is_dir():
                    info.mode, info.type = 0o755, tarfile.DIRTYPE
                    tar.addfile(info)
                else:
                    info.mode = 0o755 if relative.parent == Path("usr/bin") else 0o644
                    info.size = file.stat().st_size
                    with file.open("rb") as source:
                        tar.addfile(info, source)
    (work / "debian-binary").write_bytes(b"2.0\n")
    with output.open("xb") as archive:
        archive.write(b"!<arch>\n")
        for name in ("debian-binary", "control.tar.xz", "data.tar.xz"):
            file = work / name
            size = file.stat().st_size
            archive.write(f"{name + '/':<16}{epoch:<12}{0:<6}{0:<6}{'100644':<8}{size:<10}\x60\n".encode("ascii"))
            with file.open("rb") as source:
                shutil.copyfileobj(source, archive)
            if size % 2:
                archive.write(b"\n")
