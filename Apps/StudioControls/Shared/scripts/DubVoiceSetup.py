"""Install a selected dubbing voice inside Studio Controls' private Python directory."""

import os
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from SubtitleTranslation import PIP_DIGEST, PIP_WHEEL, download, install_with_pip


PIPER = "https://huggingface.co/rhasspy/piper-voices/resolve/b955d4c0b44d917ff51af8cd5710545f874ccc54/en/en_US/lessac/medium/"
KOKORO = "https://github.com/thewh1teagle/kokoro-onnx/releases/download/model-files-v1.1/"
QWEN = "Qwen/Qwen3-TTS-12Hz-1.7B-Base"
QWEN_REVISION = "fd4b254389122332181a7c3db7f27e918eec64e3"


def run(*args):
    subprocess.run([sys.executable, "-I", *args], check=True)


def phase(name):
    print(f"STUDIO_PHASE {name}", flush=True)


def download_hub_model(repo, revision, directory):
    from huggingface_hub import HfApi, hf_hub_url

    manifest = HfApi().model_info(repo, revision=revision, files_metadata=True, token=False)
    if manifest.sha != revision or not manifest.siblings:
        raise ValueError("Unexpected voice model revision")
    root = Path(directory)
    for entry in manifest.siblings:
        name = entry.rfilename
        if name == ".gitattributes":
            continue
        relative = PurePosixPath(name)
        if not relative.parts or any(
            part in {".", ".."} or not re.fullmatch(r"[A-Za-z0-9._-]+", part) for part in relative.parts
        ):
            raise ValueError("Unexpected voice model filename")
        if type(entry.size) is not int or entry.size < 0:
            raise ValueError("Missing voice model file size")
        digest = entry.lfs.sha256 if entry.lfs is not None else None
        if relative.suffix == ".safetensors" and not re.fullmatch(r"[a-f0-9]{64}", digest or ""):
            raise ValueError("Missing voice model checksum")
        target = root.joinpath(*relative.parts)
        target.parent.mkdir(parents=True, exist_ok=True)
        download(hf_hub_url(repo, name, revision=revision), target, digest=digest, expected_size=entry.size)


def setup(profile):
    root = Path(sys.executable).parent if sys.platform == "win32" else Path(sys.prefix)
    models = root / "model"
    models.mkdir()
    with tempfile.TemporaryDirectory(dir=root) as work:
        pip_wheel = Path(work) / PIP_WHEEL.rsplit("/", 1)[-1]
        download(PIP_WHEEL, pip_wheel, PIP_DIGEST)

        def install(*requirements, index="https://pypi.org/simple", flags=("--only-binary=:all:",)):
            install_with_pip(pip_wheel, ["--no-cache-dir", "--prefix", str(root), "--index-url", index, *flags, *requirements])

        if profile == "piper":
            phase("runtime")
            install("piper-tts==1.9.0")
            phase("model")
            voice = "en_US-lessac-medium.onnx"
            download(PIPER + voice, models / voice, "5efe09e69902187827af646e1a6e9d269dee769f9877d17b16b1b46eeaaf019f",
                     63201294)
            download(PIPER + voice + ".json", models / (voice + ".json"), expected_size=4885)
            download(PIPER + "MODEL_CARD", models / "MODEL_CARD")
        elif profile == "kokoro":
            phase("runtime")
            install("kokoro-onnx==0.6.1", "soundfile==0.13.1")
            phase("model")
            download(KOKORO + "kokoro-v1.0.onnx", models / "kokoro-v1.0.onnx",
                     "beb0d1848dee9a49da392cc3df26958d46cfa35d321edf434f52949153f0df3a", 325505369)
            download(KOKORO + "voices-v1.0.bin", models / "voices-v1.0.bin",
                     "bca610b8308e8d99f32e6fe4197e7ec01679264efed0cac9140fe9c29f1fbf7d", 28214398)
        elif profile == "qwen":
            phase("cuda")
            install("torch==2.8.0+cu128", "torchaudio==2.8.0+cu128", index="https://download.pytorch.org/whl/cu128")
            run("-c", "import torch; assert torch.cuda.is_available() and torch.cuda.is_bf16_supported(); torch.zeros(1,device='cuda')")
            phase("runtime")
            # SoX's Python shim ships as a source distribution. No SoX binary is needed for a decoded WAV reference.
            install("setuptools==80.9.0", "wheel==0.45.1")
            install("sox==1.5.0", flags=("--only-binary=:all:", "--no-binary=sox", "--no-build-isolation"))
            install("qwen-tts==0.1.1", "soundfile==0.13.1")
            phase("model")
            run(str(Path(__file__).resolve()), "--download-hub-model", QWEN, QWEN_REVISION, str(models))
        else:
            raise ValueError("Unknown voice profile")
    token = root / ".ready"
    phase("verify")
    os.environ["HF_HUB_OFFLINE"] = "1"
    run(str(Path(__file__).with_name("DubRecording.py")), "--check-engine", profile, "--model", str(models))
    token.touch()


if __name__ == "__main__":
    if sys.argv[1:2] == ["--download-hub-model"]:
        download_hub_model(*sys.argv[2:])
    else:
        setup(sys.argv[1])
