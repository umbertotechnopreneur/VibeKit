"""Private GTK worker for per-user speech tools and transcription of a closed recording."""

import argparse
import contextlib
import ctypes as ct
import hashlib
import http.client
import json
import os
import platform
import re
import shutil
import signal
import subprocess
import sys
import tarfile
import tempfile
import urllib.error
import urllib.request
import zipfile
from dataclasses import dataclass
from pathlib import Path, PurePosixPath

from studio_paths import user_data_home

DOWNLOAD = "The tools could not be downloaded. Check your internet connection and try again."
INTEGRITY = "The download did not pass verification. Try installing the tools again."
STORAGE = "Could not install the tools. Check free space and write access to your user folder."
GPU = "The selected GPU backend could not run. Check the graphics driver and selected hardware."
AUDIO = "FFmpeg could not read the selected audio track. Check the recording and track number."
RECOGNITION = "Speech recognition failed. Check the model and spoken language."
EMPTY = "No timed speech was found. Check the recording and spoken language."
BUSY = "Finish saving the recording and close any program writing to the file, then try again."
OUTPUT = "Could not save the subtitles. Check free space and write access to the recording folder."


class SpeechError(Exception):
    """Contains a fixed translation key, independent of paths, credentials, or speech."""


@dataclass(frozen=True)
class Asset:
    url: str
    size: int
    digest: str
    kind: str


LEMONADE = "https://github.com/lemonade-sdk/whisper.cpp-rocm/releases/download/v1.8.4/whisper-v1.8.4-linux-"
OCI = "https://ghcr.io/v2/ggml-org/whisper.cpp/blobs/sha256:"
CUDA_LAYER = "0ad91c4643607c790e36b6b76a2450bb45fe8c569bd154b67d89df25a202c6b8"
WHEELS = "https://files.pythonhosted.org/packages/"
ASSETS = {
    "cpu": [Asset("https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-ubuntu-x64.tar.gz", 10413708,
                  "a6199027fe5b4239c84171d2bca4c0ff44ec86a515494d5a39b237b212d429bd", "tar")],
    "vulkan": [Asset(LEMONADE + "vulkan-x86_64.tar.gz", 43770408,
                     "55d0bdf9be7092ed8148b27d26353f5755446381eb9e1e5b6b00d5c761d813b1", "tar")],
    # Application layer of the official Linux/amd64 main-cuda manifest, sha256:3ae06d6a…817ec9e.
    # Extract only native speech binaries; use NVIDIA's redistributables and the host's own GPU driver.
    "cuda": [
        Asset(OCI + CUDA_LAYER, 356602468, CUDA_LAYER, "oci"),
        Asset(WHEELS + "cc/78/edb119083ca2ff0f09ab0cd597e97775ac3f575b8aa0caf10d68ed49e032/"
              "nvidia_cuda_runtime-13.0.48-py3-none-manylinux2014_x86_64.manylinux_2_17_x86_64.whl",
              2242632, "5b54d12087a1abff81a4cbfa6556876e3afea1fc60da2e0816da374619810c89", "wheel"),
        Asset(WHEELS + "5a/99/210e113dde53955e97042bd76dc4ad927eca04c5b4645ec157cc59f4f3ae/"
              "nvidia_cublas-13.0.0.19-py3-none-manylinux_2_27_x86_64.whl",
              419392356, "f6723af2e8e2600a11dc384037d90d9bf93070e346c24ef2e8f9001658c99896", "wheel"),
    ],
    "model": [Asset("https://huggingface.co/ggerganov/whisper.cpp/resolve/"
                    "5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base-q5_1.bin",
                    59707625, "422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898", "model")],
    "ffmpeg": [Asset(WHEELS + "a0/2d/43c8522a2038e9d0e7dbdf3a61195ecc31ca576fb1527a528c877e87d973/"
                     "imageio_ffmpeg-0.6.0-py3-none-manylinux2014_x86_64.whl",
                     29498237, "c7e46fcec401dd990405049d2e2f475e2b397779df2519b544b8aab515195282", "wheel")],
}
MODEL = "ggml-base-q5_1.bin"


def emit(**fields):
    print(json.dumps(fields, ensure_ascii=True), flush=True)


def component_dir(key):
    return user_data_home() / "VibeWare/StudioControls/SubtitleTools" / f"{key}-{ASSETS[key][0].digest[:12]}"


def component_file(key):
    return component_dir(key) / {"ffmpeg": "ffmpeg", "model": MODEL}.get(key, "whisper-cli")


def ready(key):
    return component_file(key).is_file() and (component_dir(key) / ".complete").is_file()


def installed(args):
    custom = args.hardware == "custom"
    backend = "vulkan" if args.hardware in ("amd", "intel") else args.hardware
    cli = (args.engine or shutil.which("whisper-cli")) if custom else str(component_file(backend)) if ready(backend) else None
    model = args.model if custom and args.model else str(component_file("model")) if ready("model") else None
    configured_decoder = args.ffmpeg if args.ffmpeg and (custom or os.access(args.ffmpeg, os.X_OK)) else None
    ffmpeg = configured_decoder or shutil.which("ffmpeg") or (str(component_file("ffmpeg")) if ready("ffmpeg") else None)
    return cli, model, ffmpeg


def usable(paths):
    cli, model, ffmpeg = paths
    return bool(cli and model and ffmpeg and os.path.isfile(model) and os.access(cli, os.X_OK) and os.access(ffmpeg, os.X_OK))


def open_download(asset):
    request = urllib.request.Request(asset.url)
    if asset.kind == "oci":
        auth = "https://ghcr.io/token?service=ghcr.io&scope=repository:ggml-org/whisper.cpp:pull"
        with urllib.request.urlopen(auth, timeout=30) as response:
            token = json.load(response)["token"]
        request.add_unredirected_header("Authorization", "Bearer " + token)
    return urllib.request.urlopen(request, timeout=60)


def fetch(asset, path, report):
    digest = hashlib.sha256()
    size = 0
    try:
        with open_download(asset) as source, path.open("xb") as output:
            while block := source.read(1024 * 1024):
                size += len(block)
                if size > asset.size:
                    raise SpeechError(INTEGRITY)
                digest.update(block)
                output.write(block)
                report(size)
    except (urllib.error.URLError, http.client.HTTPException, TimeoutError) as e:
        raise SpeechError(DOWNLOAD) from e
    if size != asset.size or digest.hexdigest() != asset.digest:
        raise SpeechError(INTEGRITY)


LIBRARY = re.compile(r"lib(?:whisper|ggml(?:-[a-z0-9-]+)?)\.so(?:\.\d+)*")


def unpack(asset, download, destination):
    if asset.kind == "model":
        download.rename(destination / MODEL)
        return
    if asset.kind == "wheel":
        names = {"imageio_ffmpeg/binaries/ffmpeg-linux-x86_64-v7.0.2": "ffmpeg",
                 "imageio_ffmpeg-0.6.0.dist-info/LICENSE": "LICENSE-imageio-ffmpeg"}
        for lib in ("libcudart.so.13", "libcublas.so.13", "libcublasLt.so.13"):
            names["nvidia/cu13/lib/" + lib] = lib
        with zipfile.ZipFile(download) as archive:
            for entry in archive.infolist():
                name = names.get(entry.filename)
                member = PurePosixPath(entry.filename)
                if member.parts and member.parts[0].endswith(".dist-info") and member.name.lower().startswith(("license", "copying")):
                    name = member.parts[0] + "-" + member.name
                if name:
                    with archive.open(entry) as source, (destination / name).open("xb") as target:
                        shutil.copyfileobj(source, target)
                    (destination / name).chmod(0o700)
        return
    with tarfile.open(download, mode="r|gz") as archive:
        for entry in archive:
            member = PurePosixPath(entry.name)
            if entry.isfile() and (entry.name == "app/LICENSE" or (asset.kind == "tar" and member.name == "README.txt")):
                with archive.extractfile(entry) as source, (destination / member.name).open("xb") as target:
                    shutil.copyfileobj(source, target)
                continue
            if asset.kind == "oci" and str(member.parent) != "app/build/bin":
                continue
            name = member.name
            if name != "whisper-cli" and not LIBRARY.fullmatch(name):
                continue
            target = destination / name
            if entry.issym() and LIBRARY.fullmatch(entry.linkname):
                target.symlink_to(entry.linkname)
            elif entry.isfile():
                with archive.extractfile(entry) as source, target.open("xb") as output:
                    shutil.copyfileobj(source, output)
                target.chmod(0o700)
            else:
                raise SpeechError(INTEGRITY)


def install(args):
    import fcntl

    if args.hardware == "custom":
        if not usable(installed(args)):
            raise SpeechError(RECOGNITION)
        return
    if platform.machine().lower() not in ("x86_64", "amd64"):
        raise SpeechError("Managed speech tools require an x86-64 Linux system.")
    engine = "vulkan" if args.hardware in ("amd", "intel") else args.hardware
    keys = [engine, "model"]
    if not (args.ffmpeg and os.access(args.ffmpeg, os.X_OK)) and not shutil.which("ffmpeg"):
        keys.append("ffmpeg")
    root = component_dir(engine).parent
    root.mkdir(mode=0o700, parents=True, exist_ok=True)
    with (root / ".install.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        missing = [k for k in keys if not ready(k)]
        total = sum(a.size for k in missing for a in ASSETS[k])
        done = 0
        last_percent = -1

        def progress(count):
            nonlocal last_percent
            percent = min(99, int(100 * (done + count) / total))
            if percent != last_percent:
                emit(progress=percent)
                last_percent = percent

        for key in missing:
            with tempfile.TemporaryDirectory(prefix=".install-", dir=root) as temp:
                tmp = Path(temp)
                files = tmp / "files"
                files.mkdir()
                for asset in ASSETS[key]:
                    download = tmp / "download"
                    fetch(asset, download, progress)
                    unpack(asset, download, files)
                    download.unlink(missing_ok=True)
                    done += asset.size
                if not (files / component_file(key).name).is_file():
                    raise SpeechError(INTEGRITY)
                (files / ".complete").touch()
                destination = component_dir(key)
                if destination.exists():
                    previous = tmp / "previous"
                    destination.rename(previous)
                    try:
                        files.rename(destination)
                    except BaseException:
                        previous.rename(destination)
                        raise
                else:
                    files.rename(destination)
        emit(progress=100)


def vulkan_index(vendor):
    # Restrict GGML to a physical Vulkan index from the chosen vendor, including on hybrid laptops.
    class ApplicationInfo(ct.Structure):
        _fields_ = [("type", ct.c_uint32), ("next", ct.c_void_p), ("name", ct.c_char_p),
                    ("version", ct.c_uint32), ("engine", ct.c_char_p), ("engine_version", ct.c_uint32),
                    ("api_version", ct.c_uint32)]

    class InstanceInfo(ct.Structure):
        _fields_ = [("type", ct.c_uint32), ("next", ct.c_void_p), ("flags", ct.c_uint32), ("app", ct.POINTER(ApplicationInfo)),
                    ("layers", ct.c_uint32), ("layer_names", ct.c_void_p),
                    ("extensions", ct.c_uint32), ("extension_names", ct.c_void_p)]
    try:
        vk = ct.CDLL("libvulkan.so.1")
    except OSError as e:
        raise SpeechError(GPU) from e
    vk.vkCreateInstance.argtypes = [ct.POINTER(InstanceInfo), ct.c_void_p, ct.POINTER(ct.c_void_p)]
    vk.vkEnumeratePhysicalDevices.argtypes = [ct.c_void_p, ct.POINTER(ct.c_uint32), ct.POINTER(ct.c_void_p)]
    vk.vkGetPhysicalDeviceProperties.argtypes = [ct.c_void_p, ct.c_void_p]
    vk.vkGetPhysicalDeviceProperties.restype = None
    vk.vkDestroyInstance.argtypes = [ct.c_void_p, ct.c_void_p]
    vk.vkDestroyInstance.restype = None
    app = ApplicationInfo(api_version=(1 << 22 | 2 << 12))
    info = InstanceInfo(type=1, app=ct.pointer(app))
    instance = ct.c_void_p()
    if vk.vkCreateInstance(ct.byref(info), None, ct.byref(instance)) != 0:
        raise SpeechError(GPU)
    try:
        count = ct.c_uint32()
        if vk.vkEnumeratePhysicalDevices(instance, ct.byref(count), None) != 0 or not 0 < count.value <= 128:
            raise SpeechError(GPU)
        devices = (ct.c_void_p * count.value)()
        if vk.vkEnumeratePhysicalDevices(instance, ct.byref(count), devices) != 0:
            raise SpeechError(GPU)
        integrated = None
        for index, device in enumerate(devices):
            # VkPhysicalDeviceProperties begins with apiVersion, driverVersion, vendorID, deviceID and deviceType.
            props = (ct.c_uint32 * 256)()
            vk.vkGetPhysicalDeviceProperties(ct.c_void_p(device), ct.byref(props))
            if props[2] == vendor and props[0] >= app.api_version:
                if props[4] == 2:
                    return index
                if props[4] == 1 and integrated is None:
                    integrated = index
        if integrated is not None:
            return integrated
        raise SpeechError(GPU)
    finally:
        vk.vkDestroyInstance(instance, None)


@contextlib.contextmanager
def closed_file(path):
    import fcntl

    def busy(*_):
        raise SpeechError(BUSY)

    if not path or not Path(path).is_file():
        raise SpeechError("Choose an existing recording file.")
    previous = signal.signal(signal.SIGIO, busy)
    try:
        with open(path, "rb") as src:
            try:
                # A Linux read lease fails immediately while any writer owns the inode (including paused OBS).
                fcntl.fcntl(src.fileno(), fcntl.F_SETLEASE, fcntl.F_RDLCK)
            except OSError as e:
                raise SpeechError(BUSY) from e
            yield src
    finally:
        signal.signal(signal.SIGIO, previous)


def run(args, work, env, error, *, source_fd=None, backend=None):
    try:
        process = subprocess.Popen(args, cwd=work, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                   stderr=subprocess.PIPE if backend else subprocess.DEVNULL,
                                   pass_fds=() if source_fd is None else (source_fd,))
    except OSError as e:
        raise SpeechError(error) from e
    try:
        active = False
        if backend:
            marker = re.compile(rb"whisper_backend_init_gpu: using " + backend + rb"[0-9]+ backend")
            with process.stderr:
                for line in process.stderr:
                    if marker.fullmatch(line.strip()):
                        active = True
                    if line.startswith(b"whisper_backend_init_gpu:") and (b"no GPU found" in line or b"failed to initialize" in line):
                        raise SpeechError(GPU)
        if process.wait() != 0 or (backend and not active):
            raise SpeechError(error)
    finally:
        if process.poll() is None:
            process.kill()
            process.wait()


def publish(source, recording, language, fmt):
    root = recording.parent
    stem = recording.stem + (("." + language) if language != "auto" else "")
    with tempfile.NamedTemporaryFile(prefix=".studio-subtitles-", dir=root) as staging:
        with source.open("rb") as stream:
            shutil.copyfileobj(stream, staging)
        staging.flush()
        version = 1
        while True:
            suffix = f" ({version})" if version > 1 else ""
            path = root / f"{stem}{suffix}.{fmt}"
            try:
                os.link(staging.name, path)
                return str(path)
            except FileExistsError:
                version += 1


def extract(args):
    if args.language != "auto" and not re.fullmatch("[a-z]{2,3}", args.language):
        raise SpeechError(RECOGNITION)
    cli, model, ffmpeg = installed(args)
    if not usable((cli, model, ffmpeg)):
        raise SpeechError("Install the speech tools or configure your local tools first.")
    env = os.environ.copy()
    backend = None
    if args.hardware != "custom":
        key = "vulkan" if args.hardware in ("amd", "intel") else args.hardware
        env["LD_LIBRARY_PATH"] = str(component_dir(key)) + (":" + env["LD_LIBRARY_PATH"] if env.get("LD_LIBRARY_PATH") else "")
        if args.hardware in ("amd", "intel"):
            env["GGML_VK_VISIBLE_DEVICES"] = str(vulkan_index(0x1002 if args.hardware == "amd" else 0x8086))
            backend = b"Vulkan"
        elif args.hardware == "cuda":
            backend = b"CUDA"
    with closed_file(args.input) as media, tempfile.TemporaryDirectory(prefix="studio-subtitles-") as temp:
        fd = media.fileno()
        run([ffmpeg, "-nostdin", "-v", "error", "-protocol_whitelist", "file", "-i", f"/proc/self/fd/{fd}",
             "-map", f"0:a:{args.track - 1}", "-af", "aresample=async=1:first_pts=0", "-ac", "1", "-ar", "16000",
             "-c:a", "pcm_s16le", "speech.wav"], temp, os.environ, AUDIO, source_fd=fd)
        args_cli = [cli, "-m", os.path.abspath(model), "-l", args.language, "-f", "speech.wav", "-o" + args.format, "-of", "transcript"]
        if args.hardware == "cpu":
            args_cli.append("--no-gpu")
        run(args_cli, temp, env, GPU if backend else RECOGNITION, backend=backend)
        transcript = Path(temp) / ("transcript." + args.format)
        if not transcript.is_file():
            raise SpeechError(RECOGNITION)
        timed = False
        with transcript.open(encoding="utf-8-sig") as source:
            for line in source:
                text = line.strip()
                if not text:
                    timed = False
                elif re.match(r"(?:\d+:)?\d\d:\d\d[,.]\d{3}\s+-->\s+(?:\d+:)?\d\d:\d\d[,.]\d{3}", text):
                    timed = True
                elif timed and text != "[BLANK_AUDIO]":
                    break
            else:
                raise SpeechError(EMPTY)
        return publish(transcript, Path(args.input).absolute(), args.language, args.format)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=("status", "install", "extract"))
    parser.add_argument("--hardware", choices=("cpu", "amd", "intel", "cuda", "custom"), default="cpu")
    for name in ("input", "engine", "model", "ffmpeg"):
        parser.add_argument("--" + name)
    parser.add_argument("--language", default="auto")
    parser.add_argument("--format", choices=("srt", "vtt"), default="srt")
    parser.add_argument("--track", type=int, choices=range(1, 7), default=1)
    args = parser.parse_args()
    os.umask(0o077)

    def cancel(*_):
        raise KeyboardInterrupt

    signal.signal(signal.SIGTERM, cancel)
    try:
        if args.action == "extract":
            emit(path=extract(args))
        else:
            if args.action == "install":
                install(args)
            emit(ready=usable(installed(args)))
        return 0
    except KeyboardInterrupt:
        return 130
    except SpeechError as e:
        emit(error=str(e))
    except (ValueError, zipfile.BadZipFile, tarfile.TarError):
        emit(error=INTEGRITY if args.action == "install" else RECOGNITION)
    except OSError:
        emit(error=STORAGE if args.action == "install" else OUTPUT)
    return 1


if __name__ == "__main__":
    sys.exit(main())
