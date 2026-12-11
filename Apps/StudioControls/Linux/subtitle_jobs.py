"""Local, cancellable subtitle workers used by the GTK page."""

import json
import os
import runpy
import shutil
import signal
import subprocess
import sys
import tempfile
import threading
from concurrent.futures import CancelledError
from functools import cache
from pathlib import Path
from types import SimpleNamespace

from studio_bridge import host_command
from subtitle_speech import SpeechError, installed, publish

SPEECH = Path(__file__).with_name("subtitle_speech.py")
ARGOS = Path(__file__).resolve().parents[1] / "Shared/scripts/SubtitleTranslation.py"
DUB = ARGOS.with_name("DubRecording.py")
DUB_SETUP = ARGOS.with_name("DubVoiceSetup.py")
DUB_PROFILES = (("piper", "Piper · lightweight CPU"), ("kokoro", "Kokoro · higher quality CPU"),
                ("qwen", "Qwen3-TTS · NVIDIA CUDA, voice sample"))
DEFAULTS = {"hardware": "cpu", "language": "en", "translation": "codex", "targets": [],
            "format": "srt", "track": 1, "model": "", "ffmpeg": "", "engine": "",
            "ollama": "qwen2.5:7b", "last_recording": "", "dub_enabled": False, "dub_profile": "piper",
            "dub_ranges": "", "dub_video": False}


def translation_targets(prefs):
    targets = [] if prefs["translation"] == "codex" else list(prefs["targets"])
    if prefs["dub_enabled"] and prefs["language"] != "en" and prefs["translation"] != "codex" and "en" not in targets:
        targets.append("en")
    return targets


def dub_environment(directory, profile):
    return directory / "dub-voices" / profile


def dub_ready(directory, profile):
    root = dub_environment(directory, profile)
    return (root / ".ready").is_file() and (root / "bin/python").is_file()


@cache
def _argos_readiness_check():
    return runpy.run_path(str(ARGOS))["is_linux_ready"]


def translation_tools_ready(directory, source, targets):
    check = _argos_readiness_check()
    return all(check(directory / "subtitle-translation", source, target) for target in targets)


class SubtitleJob:
    def __init__(self, directory, status, progress, published, downloads=None):
        self.directory = directory
        self.translation_directory = directory / "subtitle-translation"
        self.status = status
        self.progress = progress
        self.published = published
        self.downloads = downloads
        self.lock = threading.Lock()
        self.cancelled = threading.Event()
        self.process = None

    def cancel(self):
        self.cancelled.set()
        with self.lock:
            process = self.process
        if process is None or process.poll() is not None:
            return
        self._signal(process, signal.SIGTERM)
        timer = threading.Timer(3, self._signal, args=(process, signal.SIGKILL))
        timer.daemon = True
        timer.start()

    @staticmethod
    def _signal(process, sig):
        if process.poll() is None:
            try:
                os.killpg(process.pid, sig)
            except ProcessLookupError:
                pass

    def _run(self, command, error, env=None):
        with self.lock:
            if self.cancelled.is_set():
                raise CancelledError()
            self.process = process = subprocess.Popen(
                command, start_new_session=True, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL, text=True, encoding="utf-8", errors="replace", env=env,
            )
        result = {}
        try:
            with process:
                for line in process.stdout:
                    if line.startswith("STUDIO_PROGRESS "):
                        self.progress(int(line.split()[1]))
                        continue
                    if line.startswith("STUDIO_PHASE "):
                        self.status({
                            "cuda": "Installing the NVIDIA CUDA runtime…",
                            "runtime": "Installing the voice engine…",
                            "model": "Downloading the voice model…",
                            "verify": "Checking the voice model…",
                        }.get(line.split()[1], error))
                        continue
                    try:
                        packet = json.loads(line)
                    except ValueError:
                        continue
                    if isinstance(packet, dict):
                        if isinstance(packet.get("download"), dict):
                            download = packet["download"]
                            name = download.get("name")
                            received = download.get("receivedBytes")
                            total = download.get("totalBytes")
                            if (self.downloads is not None and isinstance(name, str) and type(received) is int
                                    and received >= 0 and (total is None or type(total) is int and total >= 0)):
                                self.downloads(name, received, total)
                        elif isinstance(packet.get("progress"), (float, int)):
                            self.progress(packet["progress"])
                        elif isinstance(packet.get("status"), str):
                            self.status(packet["status"])
                        else:
                            result = packet
            if self.cancelled.is_set():
                raise CancelledError()
            if process.returncode or result.get("ok") is False:
                raise ValueError(result.get("error") or error)
            return result
        finally:
            with self.lock:
                self.process = None

    def install_dub(self, profile):
        if dub_ready(self.directory, profile):
            return
        root = dub_environment(self.directory, profile)
        root.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=root.parent) as work:
            stage = Path(work) / "voice"
            self.status("Preparing the local voice environment…")
            self._run([sys.executable, "-B", "-m", "venv", "--without-pip", str(stage)],
                      "Could not create the voice environment. Check that Python venv is available.")
            env = dict(os.environ, HF_HOME=str(stage / "huggingface"))
            self._run([str(stage / "bin/python"), "-B", str(DUB_SETUP), profile],
                      "Could not install the selected voice profile.", env)
            if root.exists() and not dub_ready(self.directory, profile):
                raise ValueError("The selected voice profile has an incomplete installation.")
            if not root.exists():
                stage.rename(root)

    def dub(self, media, english, prefs):
        profile = prefs["dub_profile"]
        if not dub_ready(self.directory, profile):
            raise ValueError("Download and install the selected voice profile first.")
        root = dub_environment(self.directory, profile)
        ffmpeg = installed(SimpleNamespace(**prefs))[2]
        ffprobe = shutil.which("ffprobe")
        if not ffmpeg or not ffprobe:
            raise ValueError("English dubbing requires FFmpeg and ffprobe.")
        self.status("Generating the English audio track…")
        with tempfile.TemporaryDirectory(prefix=".studio-dub-", dir=Path(media).parent) as directory:
            work = Path(directory)
            command = [str(root / "bin/python"), "-B", str(DUB), "--media", media, "--srt", str(english),
                       "--engine", profile, "--model", str(root / "model"), "--ffmpeg", ffmpeg,
                       "--ffprobe", ffprobe, "--audio-track", str(prefs["track"]), "--progress",
                       "--keep-original", prefs["dub_ranges"], "--work-dir", str(work)]
            if prefs["dub_video"]:
                command.append("--mux")
            if profile == "qwen":
                command.extend(["--reference", prefs["dub_sample"]])
                if prefs["dub_transcript"]:
                    transcript = work / "reference.txt"
                    transcript.write_text(prefs["dub_transcript"], encoding="utf-8")
                    command.extend(["--reference-text", str(transcript)])
            env = dict(os.environ, HF_HUB_OFFLINE="1", HF_HOME=str(root / "huggingface"))
            self._run(command, "Could not generate the English track. Check the audio and subtitle files, time ranges and existing exports.", env)
        recording = Path(media)
        self.published("English audio", "en", str(recording.with_name(recording.stem + ".dub.en.m4a")))
        if prefs["dub_video"]:
            self.published("Video with both audio tracks", "en", str(recording.with_name(recording.stem + ".dub.en.mkv")))

    def preview_voice(self, sample, transcript, phrase, language, ffmpeg, output):
        root = dub_environment(self.directory, "qwen")
        with tempfile.TemporaryDirectory(prefix="studio-voice-preview-") as directory:
            work = Path(directory)
            text = work / "phrase.txt"
            reference = work / "reference.txt"
            text.write_text(phrase, encoding="utf-8")
            reference.write_text(transcript, encoding="utf-8")
            command = [str(root / "bin/python"), "-B", str(DUB), "--engine", "qwen",
                       "--model", str(root / "model"), "--reference", sample, "--reference-text", str(reference),
                       "--ffmpeg", ffmpeg, "--work-dir", str(work), "--preview-text", str(text),
                       "--preview-language", language, "--preview-output", str(output)]
            env = dict(os.environ, HF_HUB_OFFLINE="1", HF_HOME=str(root / "huggingface"))
            self._run(command, "Could not synthesize the voice preview.", env)

    def run(self, install, media, prefs):
        mode = prefs["translation"]
        source = prefs["language"]
        targets = translation_targets(prefs)
        if prefs["dub_enabled"] and (source == "auto" or (source != "en" and mode == "codex")):
            raise ValueError("Choose the spoken language and a local translation method to create an English dub.")
        if targets and source == "auto":
            raise ValueError("Choose the spoken language to enable translations.")
        speech = [sys.executable, "-B", str(SPEECH), "install" if install else "extract",
                  "--hardware", prefs["hardware"]]
        if prefs["hardware"] == "custom":
            for key in ("engine", "model", "ffmpeg"):
                if prefs[key]:
                    speech.extend(["--" + key, prefs[key]])
        argos = [sys.executable, "-B", str(ARGOS)]
        if install:
            if prefs["hardware"] != "custom":
                self.status("Installing speech recognition tools…")
                if not self._run(speech, "Could not install the subtitle tools.").get("ready"):
                    raise ValueError("Could not install the subtitle tools.")
            if targets:
                self.status("Installing translation tools and models…")
                command = (
                    [*host_command(), "--subtitle-ollama", "prepare", prefs["ollama"]]
                    if mode == "ollama" else
                    [*argos, "linux-install", str(self.translation_directory), source, *targets]
                )
                self._run(command, "Could not install the subtitle tools.")
            if prefs["dub_enabled"]:
                self.install_dub(prefs["dub_profile"])
            return

        self.status("Transcribing…")
        format_name = "srt" if mode == "codex" or targets or prefs["dub_enabled"] else prefs["format"]
        response = self._run(
            [*speech, "--input", media, "--language", source, "--format", format_name, "--track", str(prefs["track"])],
            "Could not generate subtitles.",
        )
        original = Path(response["path"])
        english = original if source == "en" else None
        self.published("Original", source, str(original))
        for target in targets:
            self.status("Translating subtitles…")
            if mode == "ollama":
                output = self._run(
                    [*host_command(), "--subtitle-ollama", "translate", str(original), source, target, prefs["ollama"]],
                    "Could not generate subtitles.",
                )["path"]
            else:
                with tempfile.TemporaryDirectory(dir=original.parent) as staging:
                    draft = Path(staging) / "translation.srt"
                    self._run([*argos, "linux-translate", str(self.translation_directory), source, target,
                               str(original), str(draft)], "Download and install the models for the selected translation languages.")
                    if self.cancelled.is_set():
                        raise CancelledError()
                    try:
                        output = publish(draft, Path(media), target, "srt")
                    except SpeechError as error:
                        raise ValueError(str(error)) from error
            self.published("Translation", target, str(output))
            if target == "en":
                english = Path(output)
        if prefs["dub_enabled"] and english is not None:
            self.dub(media, english, prefs)
