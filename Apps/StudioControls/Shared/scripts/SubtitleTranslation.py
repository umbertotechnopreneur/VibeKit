"""CPU translation of completed subtitle cues using local CTranslate2 and Argos models."""

import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import subprocess
import sys
import tempfile
import time
from urllib.request import Request, urlopen
from zipfile import ZipFile


INDEX = "https://raw.githubusercontent.com/argosopentech/argospm-index/ff90de60728f7c1338ff6b75974e4c89b2442d22/index.json"
PIP_WHEEL = "https://files.pythonhosted.org/packages/44/3c/d717024885424591d5376220b5e836c2d5293ce2011523c9de23ff7bf068/pip-25.3-py3-none-any.whl"
PIP_DIGEST = "9655943313a94722b7774661c21049070f6bbb0a1516bf02f7c8d5d9201514cd"
WINDOWS_REQUIREMENTS = {
    "ctranslate2==4.9.1": "627aeb62a3a5a27266f9ebae820189c12eea8db713c8c202ea331c9ec47effcf",
    "sentencepiece==0.2.1": "4cdc7c36234fda305e85c32949c5211faaf8dd886096c7cea289ddc12a2d02de",
    "numpy==2.2.6": "c1f9540be57940698ed329904db803cf7a402f3fc200bfe599334c9bd84a40b2",
    "PyYAML==6.0.2": "7e7401d0de89a9a855c839bc697c079a4af81cf878373abd7dc625847d25cbd8",
}
CUE_TIME = re.compile(r"\d+:\d{2}:\d{2},\d{3}\s+-->\s+\d+:\d{2}:\d{2},\d{3}(?:\s+.*)?")
LANGUAGES = {"de", "en", "fr", "it", "ja", "ko", "vi", "zh"}


def fetch(url):
    return urlopen(Request(url, headers={"User-Agent": "StudioControls/0.9 (Windows; subtitle setup)"}), timeout=90)


def report_download(name, received, total):
    print(json.dumps({"download": {"name": name, "receivedBytes": received, "totalBytes": total}}), flush=True)


def download(url, path, digest=None, expected_size=None):
    checksum = hashlib.sha256() if digest else None
    size = 0
    name = url.rsplit("/", 1)[-1].split("?", 1)[0]
    with fetch(url) as response, path.open("xb") as stream:
        header = response.headers.get("Content-Length", "")
        total = expected_size if expected_size is not None else int(header) if header.isdecimal() else None
        report_download(name, size, total)
        reported_at = time.monotonic()
        while chunk := response.read(1024 * 1024):
            size += len(chunk)
            if expected_size is not None and size > expected_size:
                raise ValueError("Unexpected asset size")
            if checksum is not None:
                checksum.update(chunk)
            stream.write(chunk)
            now = time.monotonic()
            if now - reported_at >= 0.35:
                report_download(name, size, total)
                reported_at = now
    if (expected_size is not None and size != expected_size) or (checksum is not None and checksum.hexdigest() != digest):
        raise ValueError("Unexpected asset checksum")
    report_download(name, size, size)


def install_with_pip(wheel, arguments):
    command = [sys.executable, "-I", "-u", "-c",
               "import runpy,sys; sys.path.insert(0,sys.argv.pop(1)); runpy.run_module('pip',run_name='__main__')",
               str(wheel), "--isolated", "--disable-pip-version-check", "install", "--no-input",
               "--progress-bar", "raw", *arguments]
    with subprocess.Popen(command, stdout=subprocess.PIPE, text=True, errors="replace") as process:
        name = "pip"
        last_report = 0
        print(json.dumps({"status": "Resolving Python packages…"}), flush=True)
        for raw in process.stdout:
            line = raw.strip()
            if match := re.match(r"Downloading ([A-Za-z0-9_.+-]+)(?:\s|$)", line):
                name = match[1]
                last_report = 0
                report_download(name, 0, None)
            elif match := re.fullmatch(r"Progress (\d+) of (\d+)", line):
                received, total = map(int, match.groups())
                now = time.monotonic()
                if now - last_report >= 0.35 or received == total:
                    report_download(name, received, total)
                    last_report = now
            elif line.startswith("Installing collected packages:"):
                print(json.dumps({"status": "Installing Python packages…"}), flush=True)
            elif line.startswith(("Building wheel for ", "Building wheels for collected packages:")):
                print(json.dumps({"status": "Building Python packages…"}), flush=True)
        if process.wait():
            raise subprocess.CalledProcessError(process.returncode, command)


def bootstrap():
    runtime = Path(sys.executable).parent if os.name == "nt" else Path(sys.prefix)
    with tempfile.TemporaryDirectory(dir=runtime) as work_dir:
        folder = Path(work_dir)
        pip = folder / PIP_WHEEL.rsplit("/", 1)[-1]
        download(PIP_WHEEL, pip, PIP_DIGEST)
        requirements = folder / "requirements.txt"
        if os.name == "nt":
            requirements.write_text("".join(f"{name} --hash=sha256:{digest}\n" for name, digest in WINDOWS_REQUIREMENTS.items()))
            flags = ["--no-deps", "--target", str(runtime / "Lib/site-packages")]
        else:
            requirements = Path(__file__).with_name("subtitle-translation-linux.lock")
            flags = []
        # Use pip for wheel installation semantics without depending on or changing the user's Python.
        install_with_pip(pip, ["--no-cache-dir", "--require-hashes", "--only-binary=:all:", *flags,
                               "--index-url", "https://pypi.org/simple", "-r", str(requirements)])
    # Embedded Python resolves its ._pth at startup, before pip has created site-packages.
    subprocess.run([sys.executable, "-I", "-c",
                    "from ctranslate2 import Translator; from sentencepiece import SentencePieceProcessor"], check=True)


def download_model(models, source, target, item):
    final = models / f"{source}-{target}"
    if final.is_dir():
        return
    url = next(link for link in item["links"] if link.startswith("https://argos-net.com/v1/"))
    with tempfile.TemporaryDirectory(dir=Path.cwd()) as work_dir:
        work = Path(work_dir)
        archive = work / "download.argosmodel"
        download(url, archive)
        stage = work / "content"
        stage.mkdir()
        with ZipFile(archive) as package:
            metadata_name, = [name for name in package.namelist() if re.fullmatch(r"[^/]+/metadata\.json", name)]
            metadata = json.loads(package.read(metadata_name))
            if (metadata["from_code"], metadata["to_code"]) != (source, target):
                raise ValueError("Unexpected language pair")
            prefix = metadata_name.split("/")[0] + "/"
            for entry in package.infolist():
                if not entry.filename.startswith(prefix) or entry.is_dir():
                    continue
                relative = PurePosixPath(entry.filename[len(prefix):])
                if not relative.parts or any(not re.fullmatch(r"[\w. -]+", p) or p in {".", ".."} for p in relative.parts):
                    raise ValueError("Invalid model path")
                if relative.parts[0] != "model" and (len(relative.parts) != 1 or relative.name not in
                        {"sentencepiece.model", "metadata.json", "README.md", "LICENSE", "LICENSE.txt"}):
                    continue
                destination = stage.joinpath(*relative.parts)
                destination.parent.mkdir(parents=True, exist_ok=True)
                with package.open(entry) as entry_data, destination.open("xb") as output:
                    shutil.copyfileobj(entry_data, output, 1024 * 1024)
        if not (stage / "model/model.bin").is_file() or not (stage / "sentencepiece.model").is_file():
            raise ValueError("Incomplete or unsupported model")
        stage.rename(final)


def install(models, source, targets):
    models.mkdir(parents=True, exist_ok=True)
    with fetch(INDEX) as response:
        catalog = {(p["from_code"], p["to_code"]): p for p in json.load(response)
                   if p.get("type", "translate") == "translate" and p.get("from_code") and p.get("to_code")}
    for target in targets:
        if source == target:
            continue
        route = [(source, target)] if (source, target) in catalog else [(source, "en"), ("en", target)]
        for pair in route:
            download_model(models, *pair, catalog[pair])


def translate_pass(model_dir, sentences):
    import ctranslate2
    import sentencepiece

    metadata = json.loads((model_dir / "metadata.json").read_text(encoding="utf8"))
    prefix = metadata.get("target_prefix")
    tokenizer = sentencepiece.SentencePieceProcessor(model_file=str(model_dir / "sentencepiece.model"))
    translator = ctranslate2.Translator(str(model_dir / "model"), device="cpu", intra_threads=4)
    translated = []
    for i in range(0, len(sentences), 32):
        batch = tokenizer.encode(sentences[i:i+32], out_type=str)
        results = translator.translate_batch(batch, target_prefix=[[prefix]] * len(batch) if prefix else None,
                                             beam_size=4, length_penalty=0.2, replace_unknowns=True)
        for result in results:
            tokens = result.hypotheses[0]
            if prefix and tokens[:1] == [prefix]:
                tokens = tokens[1:]
            text = tokenizer.decode_pieces(tokens).strip()
            if not text:
                raise ValueError("Empty subtitle translation")
            translated.append(text)
    return translated


def translate_texts(models, source, target, text):
    direct = models / f"{source}-{target}"
    route = [direct] if direct.is_dir() else [models / f"{source}-en", models / f"en-{target}"]
    for model_dir in route:
        text = translate_pass(model_dir, text)
    return text


def translate(models, source, target, source_srt, output_srt):
    document = source_srt.read_text(encoding="utf-8-sig").strip()
    cues = []
    text = []
    for block in re.split(r"\n[\t ]*\n(?:[\t ]*\n)*", document):
        lines = block.splitlines()
        if len(lines) < 3 or not lines[0].strip().isascii() or not lines[0].strip().isdigit() or not CUE_TIME.fullmatch(lines[1].strip()):
            raise ValueError("Invalid SRT")
        cues.append(lines[:2])
        text.append(" ".join(line.strip() for line in lines[2:]))
    text = translate_texts(models, source, target, text)
    with output_srt.open("x", encoding="utf-8", newline="\n") as output:
        for (index, timing), value in zip(cues, text, strict=True):
            output.write(f"{index}\n{timing}\n{value}\n\n")


def linux_runtime(root):
    # A system Python upgrade needs a matching venv. Language models are independent of the ABI.
    return Path(root) / f"runtime-ct2-4.9.1-py{sys.version_info.major}{sys.version_info.minor}"


def is_linux_ready(root, source, target):
    if source not in LANGUAGES or target not in LANGUAGES:
        return False
    if source == target:
        return True
    root = Path(root)

    def installed(src, dst):
        folder = root / "models" / f"{src}-{dst}"
        return (folder / "model/model.bin").is_file() and (folder / "sentencepiece.model").is_file()

    return (linux_runtime(root) / "bin/python").is_file() and (
        installed(source, target) or (installed(source, "en") and installed("en", target)))


def linux_setup(root, source, targets):
    import fcntl
    import venv

    if not any(code != source for code in targets):
        return
    root.mkdir(parents=True, exist_ok=True)
    runtime = linux_runtime(root)
    worker = str(Path(__file__).resolve())
    models = root / "models"
    with (root / "setup.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        with tempfile.TemporaryDirectory(dir=root) as work:
            if not runtime.is_dir():
                stage = Path(work) / "runtime"
                venv.EnvBuilder(with_pip=False).create(stage)
                subprocess.run([str(stage / "bin/python"), "-I", worker, "bootstrap"], cwd=work, check=True)
                stage.rename(runtime)
            if not all(is_linux_ready(root, source, target) for target in targets):
                subprocess.run([str(runtime / "bin/python"), "-I", worker, "install", str(models), source, *targets],
                               cwd=work, check=True)


if __name__ == "__main__":
    command = sys.argv[1]
    if command == "bootstrap":
        bootstrap()
    elif command == "install" and set(sys.argv[3:]) <= LANGUAGES:
        install(Path(sys.argv[2]), sys.argv[3], sys.argv[4:])
    elif command == "translate" and len(sys.argv) == 7 and set(sys.argv[3:5]) <= LANGUAGES:
        translate(Path(sys.argv[2]), sys.argv[3], sys.argv[4], Path(sys.argv[5]), Path(sys.argv[6]))
    elif command == "translate-text" and len(sys.argv) == 7 and set(sys.argv[3:5]) <= LANGUAGES:
        texts = json.loads(Path(sys.argv[5]).read_text(encoding="utf-8-sig"))
        result = translate_texts(Path(sys.argv[2]), sys.argv[3], sys.argv[4], texts)
        with Path(sys.argv[6]).open("x", encoding="utf-8") as output:
            json.dump(result, output, ensure_ascii=False)
    elif command == "linux-install" and len(sys.argv) >= 4 and set(sys.argv[3:]) <= LANGUAGES:
        # GTK sends SIGTERM to the job's process group. Unwind temporary model/runtime staging, too.
        import signal

        def cancel_install(_signal_number, _frame):
            raise SystemExit(130)

        signal.signal(signal.SIGTERM, cancel_install)
        linux_setup(Path(sys.argv[2]).resolve(), sys.argv[3], sys.argv[4:])
    elif command == "linux-translate" and len(sys.argv) == 7 and set(sys.argv[3:5]) <= LANGUAGES:
        root = Path(sys.argv[2]).resolve()
        interpreter = str(linux_runtime(root) / "bin/python")
        os.execv(interpreter, [interpreter, "-I", str(Path(__file__).resolve()), "translate",
                              str(root / "models"), *sys.argv[3:]])
    else:
        raise SystemExit("Unsupported command or language")
