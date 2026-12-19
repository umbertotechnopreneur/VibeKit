"""Apply Authenticode to Windows release packages staged from GitHub Actions."""

import hashlib
import json
import re
import shutil
import subprocess
import tempfile
import zipfile
from pathlib import Path, PurePosixPath


SIGNER = Path(__file__).with_name("Sign-WindowsReleaseFiles.ps1")


def authenticode(path, thumbprint, *, verify_only=False):
    """Use the local Windows signing session and verify the pinned signer."""
    command = [
        "pwsh", "-NoProfile", "-NonInteractive", "-File", str(SIGNER),
        "-Path", str(path), "-ExpectedThumbprint", thumbprint,
    ]
    if verify_only:
        command.append("-VerifyOnly")
    if subprocess.run(command, stdout=subprocess.DEVNULL).returncode:
        raise ValueError(f"Authenticode {'verification' if verify_only else 'signing'} failed for {path.name}.")


def portable_entries(bundle, executables):
    """Require one regular archive entry for each first-party executable."""
    entries, matched, names = [], {}, set()
    for entry in bundle.infolist():
        path = PurePosixPath(entry.filename)
        parts = entry.filename.rstrip("/").split("/")
        key = path.as_posix().casefold()
        if (not path.parts or path.is_absolute() or "\\" in entry.filename
                or any(part in {"", ".", ".."} or ":" in part or part.endswith((".", " ")) for part in parts)
                or key in names or (entry.external_attr >> 16) & 0o170000 == 0o120000
                or entry.flag_bits & 1):
            raise ValueError(f"Unsafe or duplicate member in Windows ZIP: {entry.filename}")
        names.add(key)
        entries.append(entry)
        name = path.name.casefold()
        if name in executables and not entry.is_dir():
            if name in matched:
                raise ValueError(f"Duplicate first-party executable: {path.name}")
            matched[name] = entry
    if matched.keys() != executables:
        raise ValueError(f"Missing first-party executables: {', '.join(sorted(executables - matched.keys()))}")
    return entries, matched.values()


def worktrail_documents(bundle):
    """Update the portable metadata after signing its application executable."""
    release = json.loads(bundle.read("release.json"))
    if release.get("signing") != "unsigned" or release.get("entryPoint") != "WorkTrail.exe":
        raise ValueError("Unexpected WorkTrail portable metadata.")
    release["signing"] = "signed"
    readme = bundle.read("README.txt").decode("utf-8")
    readme = readme.replace("PORTABLE UNSIGNED BUILD", "PORTABLE SIGNED BUILD")
    readme = readme.replace(
        "This unsigned build may trigger Windows security prompts. Follow the applicable policy for unsigned software.",
        "Windows checks the embedded Authenticode signature on WorkTrail.exe.",
    ).replace(
        "The adjacent ZIP.sha256 covers the archive. No files are signed by this script.",
        "The release's SHA256SUMS.txt covers the ZIP itself.",
    )
    return {
        "release.json": (json.dumps(release, ensure_ascii=False, indent=2) + "\n").encode(),
        "README.txt": readme.encode(),
    }


def sign_portable(path, executables, thumbprint, *, worktrail=False):
    """Sign first-party EXEs and rewrite the ZIP without extracting other files."""
    output_name = path.name
    if worktrail:
        if not output_name.endswith("-unsigned.zip"):
            raise ValueError(f"Unexpected WorkTrail ZIP name: {output_name}")
        output_name = output_name.removesuffix("-unsigned.zip") + "-signed.zip"
    with tempfile.TemporaryDirectory(prefix="sign-portable-", dir=path.parent) as staging:
        work = Path(staging)
        staged_zip = work / output_name
        with zipfile.ZipFile(path) as source, zipfile.ZipFile(staged_zip, "x") as target:
            entries, executable_entries = portable_entries(source, executables)
            replacements = worktrail_documents(source) if worktrail else {}
            signed_files = {}
            for entry in executable_entries:
                binary = work / PurePosixPath(entry.filename).name
                with source.open(entry) as reader, binary.open("xb") as writer:
                    shutil.copyfileobj(reader, writer)
                authenticode(binary, thumbprint)
                signed_files[entry.filename] = binary
            checksums = []
            for entry in entries:
                if worktrail and entry.filename == "SHA256SUMS.txt":
                    continue
                if entry.is_dir():
                    target.writestr(entry, b"")
                    continue
                if entry.filename in replacements:
                    data = replacements[entry.filename]
                    target.writestr(entry, data)
                    checksum = hashlib.sha256(data).hexdigest()
                else:
                    binary = signed_files.get(entry.filename)
                    reader = binary.open("rb") if binary else source.open(entry)
                    with reader, target.open(entry, "w", force_zip64=True) as writer:
                        if worktrail:
                            hashed = hashlib.sha256()
                            for chunk in iter(lambda: reader.read(1024 * 1024), b""):
                                hashed.update(chunk)
                                writer.write(chunk)
                            checksum = hashed.hexdigest()
                        else:
                            shutil.copyfileobj(reader, writer)
                if worktrail:
                    checksums.append(f"{checksum}  {entry.filename}\n")
            if worktrail:
                target.writestr("SHA256SUMS.txt", "".join(checksums))
        output = path.with_name(output_name)
        staged_zip.replace(output)
    if output != path:
        path.unlink()


def verify_packages(directory, executable_names, thumbprint):
    """Check each MSI and its corresponding portable archive before upload."""
    executables = {name.casefold() for name in executable_names}
    archives = sorted(directory.glob("*.zip"))
    installers = sorted(directory.glob("*.msi"))
    if len(archives) != 2 or len(installers) != 2:
        raise ValueError("The Windows release requires two MSI installers and two portable ZIPs.")
    for installer in installers:
        authenticode(installer, thumbprint, verify_only=True)
    for archive in archives:
        with zipfile.ZipFile(archive) as bundle, tempfile.TemporaryDirectory(prefix="verify-portable-") as folder:
            _, binaries = portable_entries(bundle, executables)
            for entry in binaries:
                path = Path(folder) / PurePosixPath(entry.filename).name
                with bundle.open(entry) as reader, path.open("xb") as writer:
                    shutil.copyfileobj(reader, writer)
                authenticode(path, thumbprint, verify_only=True)


def sign_packages(directory, executable_names, thumbprint, project):
    """Sign each staged Windows installer and portable application."""
    if not re.fullmatch(r"[0-9A-Fa-f]{40}", thumbprint):
        raise ValueError("The release certificate thumbprint must have 40 hexadecimal characters.")
    executables = {name.casefold() for name in executable_names}
    installers = sorted(directory.glob("*.msi"))
    archives = sorted(directory.glob("*.zip"))
    if len(archives) != 2 or len(installers) != 2:
        raise ValueError("The candidate must contain two Windows installers and two portable ZIPs.")
    for archive in archives:
        sign_portable(archive, executables, thumbprint, worktrail=project == "worktrail")
    for installer in installers:
        authenticode(installer, thumbprint)
