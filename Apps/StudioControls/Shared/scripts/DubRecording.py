"""Build a time-aligned English audio track from an SRT with local Piper and FFmpeg."""

import argparse
from array import array
from contextlib import nullcontext
import html
import json
import math
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import wave


RATE = 48000
TIMING = re.compile(
    r"^(\d+:\d{2}:\d{2}[,.]\d{3})\s+-->\s+(\d+:\d{2}:\d{2}[,.]\d{3})(?:\s.*)?$")


def seconds(timecode):
    hours, minutes, tail = timecode.replace(",", ".").split(":")
    return int(hours) * 3600 + int(minutes) * 60 + float(tail)


def read_subtitles(path):
    cues = []
    lines = path.read_text(encoding="utf-8-sig").strip()
    for block in re.split(r"\n[ \t]*\n", lines):
        rows = block.splitlines()
        timing = next(((i, TIMING.fullmatch(row.strip())) for i, row in enumerate(rows)
                       if TIMING.fullmatch(row.strip())), None)
        if timing is None:
            raise ValueError("Invalid SRT timecode.")
        index, match = timing
        start, end = map(seconds, match.groups())
        if end <= start:
            raise ValueError("An SRT cue ends before it starts.")
        text = html.unescape(re.sub(r"<[^>]*>", "", " ".join(rows[index + 1:]))).strip()
        if text:
            cues.append((start, end, text))
    if not cues:
        raise ValueError("No spoken lines in the English SRT.")
    return sorted(cues, key=lambda cue: cue[0])


def run(args, text=None, capture=False):
    completed = subprocess.run(args, input=text.encode("utf-8") if text is not None else None,
                               stdin=subprocess.DEVNULL if text is None else None,
                               stdout=subprocess.PIPE if capture else subprocess.DEVNULL,
                               stderr=subprocess.DEVNULL, check=True)
    return completed.stdout


def media_info(ffprobe, media):
    data = json.loads(run([ffprobe, "-v", "error", "-protocol_whitelist", "file",
                           "-show_entries", "format=duration:stream=codec_type",
                           "-of", "json", str(media)], capture=True))
    duration = float(data["format"]["duration"])
    if not math.isfinite(duration) or duration <= 0:
        raise ValueError("The media duration is unavailable.")
    tracks = sum(stream["codec_type"] == "audio" for stream in data["streams"])
    video = any(stream["codec_type"] == "video" for stream in data["streams"])
    return duration, tracks, video


def original_ranges(value, duration):
    ranges = []
    for item in value.split(",") if value.strip() else []:
        start, end = map(float, item.split("-"))
        if not 0 <= start < end <= duration or (ranges and start < ranges[-1][1]):
            raise ValueError("Original ranges must be ordered, non-overlapping and within the video.")
        ranges.append((start, end))
    return ranges


def write_silence(output, frames):
    while frames > 0:
        count = min(RATE, frames)
        output.writeframesraw(bytes(count * 2))
        frames -= count


def preview_phase(message):
    print(json.dumps({"status": message}, separators=(",", ":")), flush=True)


def voice_engine(engine, model, profile_reference=None, transcript="", language="English", preview=False):
    if engine == "piper":
        from piper_tts import PiperVoice
        path = model / "en_US-lessac-medium.onnx" if model.is_dir() else model
        voice = PiperVoice.load(str(path))

        def speak(text, target):
            with wave.open(str(target), "wb") as output:
                voice.synthesize_wav(text, output)
        return speak

    import soundfile
    if engine == "kokoro":
        from kokoro_onnx import Kokoro
        voice = Kokoro(str(model / "kokoro-v1.0.onnx"), str(model / "voices-v1.0.bin"))

        def speak(text, target):
            samples, rate = voice.create(text, voice="am_michael", speed=1.0, lang="en-us")
            soundfile.write(str(target), samples, rate, subtype="PCM_16")
        return speak

    if engine != "qwen":
        raise ValueError("Unknown voice profile.")
    os.environ["HF_HUB_OFFLINE"] = "1"
    os.environ["TRANSFORMERS_OFFLINE"] = "1"
    if preview:
        preview_phase("Loading the voice model…")
    import torch
    from qwen_tts import Qwen3TTSModel
    if not torch.cuda.is_available() or not torch.cuda.is_bf16_supported():
        raise ValueError("Qwen3-TTS requires a compatible NVIDIA CUDA driver and GPU.")
    voice = Qwen3TTSModel.from_pretrained(
        str(model), device_map="cuda:0", dtype=torch.bfloat16, attn_implementation="sdpa", local_files_only=True)
    if profile_reference is None:
        return None  # Setup checks the CUDA model before the user provides a sample.
    if preview:
        preview_phase("Matching your voice…")
    prompt = voice.create_voice_clone_prompt(ref_audio=str(profile_reference), ref_text=transcript or None,
                                            x_vector_only_mode=not transcript)

    def speak(text, target):
        if preview:
            preview_phase("Synthesizing voice preview…")
        samples, rate = voice.generate_voice_clone(text=text, language=language, voice_clone_prompt=prompt)
        if preview:
            preview_phase("Writing the preview WAV…")
        soundfile.write(str(target), samples[0], rate, subtype="PCM_16")
    return speak


def raise_reference_level(reference):
    """Raise quiet reference audio to at most -3 dBFS without compression."""
    with wave.open(str(reference), "rb") as sample:
        params = sample.getparams()
        if sample.getnframes() < 3 * sample.getframerate():
            raise ValueError("Choose a clean voice sample of at least 3 seconds.")
        pcm = array("h", sample.readframes(sample.getnframes()))

    if sys.byteorder != "little":
        pcm.byteswap()
    peak = max(map(abs, pcm))
    if peak == 0:
        raise ValueError("The voice sample contains no audio.")
    gain = min(4.0, (32767 * 10 ** (-3 / 20)) / peak)
    if gain < 1.02:
        return

    adjusted = array("h", (round(value * gain) for value in pcm))
    if sys.byteorder != "little":
        adjusted.byteswap()
    with wave.open(str(reference), "wb") as sample:
        sample.setparams(params)
        sample.writeframes(adjusted.tobytes())


def prepare_voice(args, directory, ffmpeg, language="English", preview=False):
    if args.piper:
        return lambda text, target: run([args.piper, "-m", str(args.voice), "-f", str(target)], text + "\n")
    model = (args.model or args.voice).resolve(strict=True)
    if args.engine != "qwen":
        return voice_engine(args.engine, model)
    reference = directory / "reference.wav"
    if preview:
        preview_phase("Preparing the voice sample…")
    run(ffmpeg + ["-i", str(args.reference.resolve(strict=True)), "-map", "0:a:0", "-t", "30",
                  "-ar", "24000", "-ac", "1", "-c:a", "pcm_s16le", str(reference)])
    raise_reference_level(reference)
    transcript = args.reference_text.read_text(encoding="utf-8-sig").strip() if args.reference_text else ""
    return voice_engine("qwen", model, reference, transcript, language, preview)


def synthesize(args, cues, ranges, duration, directory, ffmpeg):
    raw = directory / "speech.wav"
    clip = directory / "fitted.wav"
    track = directory / "dub.wav"
    speak = prepare_voice(args, directory, ffmpeg)
    position = 0
    generated = 0
    with wave.open(str(track), "wb") as output:
        output.setparams((1, 2, RATE, 0, "NONE", "not compressed"))
        for index, (start, end, text) in enumerate(cues):
            if start >= duration or any(left <= start and end <= right for left, right in ranges):
                continue
            if any(start < right and end > left for left, right in ranges):
                raise ValueError(f"An original range crosses the subtitle at {start:.3f} s.")
            # Preserve later anchors and never speak over the next cue or a retained original range.
            next_start = cues[index + 1][0] if index + 1 < len(cues) else duration
            next_original = next((left for left, _ in ranges if left >= end), duration)
            stop = min(end, next_start, next_original, duration)
            start_frame, end_frame = round(start * RATE), round(stop * RATE)
            if end_frame <= start_frame:
                raise ValueError(f"Overlapping subtitle at {start:.3f} s.")
            raw.unlink(missing_ok=True)
            speak(text, raw)
            with wave.open(str(raw), "rb") as speech:
                speech_duration = speech.getnframes() / speech.getframerate()
            window = (end_frame - start_frame) / RATE
            factor = max(1.0, speech_duration / window)
            if not speech_duration or factor > 1.6:
                raise ValueError(f"Shorten the subtitle at {start:.3f} s and try again.")
            run(ffmpeg + ["-y", "-i", str(raw), "-af",
                          f"atempo={factor:.8f},aresample={RATE},apad,atrim=end_sample={end_frame - start_frame}",
                          "-ar", str(RATE), "-ac", "1", "-c:a", "pcm_s16le", str(clip)])
            with wave.open(str(clip), "rb") as fitted:
                frames = min(fitted.getnframes(), end_frame - start_frame)
                write_silence(output, start_frame - position)
                output.writeframesraw(fitted.readframes(frames))
            position = start_frame + frames
            generated += 1
            if args.progress:
                print(f"STUDIO_PROGRESS {100 * (index + 1) // len(cues)}", flush=True)
        write_silence(output, round(duration * RATE) - position)
    if not generated:
        raise ValueError("No English cues to dub outside the retained ranges.")
    return track


def export(args):
    media, subtitles = args.media.resolve(strict=True), args.srt.resolve(strict=True)
    ffmpeg = [args.ffmpeg, "-nostdin", "-v", "error", "-protocol_whitelist", "file"]
    duration, tracks, video = media_info(args.ffprobe, media)
    ranges = original_ranges(args.keep_original, duration)
    if ranges and not 1 <= args.audio_track <= tracks:
        raise ValueError("The original audio track was not found.")
    if args.mux and not video:
        raise ValueError("A video input is required to export a video with both audio tracks.")
    audio_output = media.with_name(media.stem + ".dub.en.m4a")
    video_output = media.with_name(media.stem + ".dub.en.mkv")
    if audio_output.exists() or (args.mux and video_output.exists()):
        raise FileExistsError("A dub already exists. Rename the earlier output before exporting again.")
    scratch = nullcontext(args.work_dir.resolve(strict=True)) if args.work_dir else tempfile.TemporaryDirectory(
        prefix=".studio-dub-", dir=media.parent)
    with scratch as temporary:
        staging = Path(temporary)
        track = synthesize(args, read_subtitles(subtitles), ranges, duration, staging, ffmpeg)
        if args.progress:
            print("STUDIO_PROGRESS -1", flush=True)
        audio = staging / audio_output.name
        inputs = ["-i", str(track)]
        mix = []
        if ranges:
            inputs += ["-i", str(media)]
            gated = "+".join(f"between(t,{start:.6f},{end:.6f})" for start, end in ranges)
            mix = ["-filter_complex",
                   f"[1:a:{args.audio_track-1}]aresample=async=1:first_pts=0,volume='{gated}':eval=frame[keep];"
                   "[0:a][keep]amix=inputs=2:duration=first:normalize=0[out]", "-map", "[out]"]
        run(ffmpeg + inputs + mix + ["-t", f"{duration:.6f}", "-c:a", "aac", "-b:a", "192k", str(audio)])
        if args.mux:
            run(ffmpeg + ["-i", str(media), "-i", str(audio), "-map", "0", "-map", "1:a:0", "-c", "copy",
                          f"-metadata:s:a:{tracks}", "language=eng", f"-metadata:s:a:{tracks}", "title=English",
                          f"-disposition:a:{tracks}", "0", str(staging / video_output.name)])
        # Exclusive creation protects previous exports, including concurrent invocations.
        outputs = [audio_output, video_output] if args.mux else [audio_output]
        published = []
        try:
            for target in outputs:
                # NTFS rename refuses to replace existing paths. On Unix link has that property.
                publish = os.rename if os.name == "nt" else os.link
                publish(staging / target.name, target)
                published.append(target)
        except OSError:
            for target in published:
                target.unlink(missing_ok=True)
            raise
    for target in outputs:
        print(target)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--media", type=Path)
    parser.add_argument("--srt", type=Path)
    parser.add_argument("--voice", type=Path, help="Custom Piper ONNX voice.")
    parser.add_argument("--model", type=Path, help="Installed model directory.")
    parser.add_argument("--engine", choices=("piper", "kokoro", "qwen"), default="piper")
    parser.add_argument("--check-engine", choices=("piper", "kokoro", "qwen"))
    parser.add_argument("--reference", type=Path, help="Local voice sample, for Qwen3-TTS.")
    parser.add_argument("--reference-text", type=Path, help="Optional local UTF-8 transcript of the voice sample.")
    parser.add_argument("--piper", help="Optional standalone Piper executable. Defaults to this Python's piper_tts.")
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--ffprobe", default="ffprobe")
    parser.add_argument("--audio-track", type=int, default=1)
    parser.add_argument("--keep-original", default="", help="Ranges in seconds, e.g. 0-35,255-287.")
    parser.add_argument("--mux", action="store_true", help="Also export a separate MKV with the English track.")
    parser.add_argument("--progress", action="store_true", help=argparse.SUPPRESS)
    parser.add_argument("--work-dir", type=Path, help=argparse.SUPPRESS)
    parser.add_argument("--preview-text", type=Path)
    parser.add_argument("--preview-output", type=Path)
    parser.add_argument("--preview-language", choices=("Auto", "English", "Italian", "German", "French",
                        "Spanish", "Portuguese", "Russian", "Chinese", "Japanese", "Korean"), default="English")
    args = parser.parse_args()
    try:
        if args.check_engine:
            if not args.model:
                parser.error("--check-engine requires --model")
            speak = voice_engine(args.check_engine, args.model)
            if speak is not None:
                speak("Welcome to my lab. I have something to show you.", args.model.parent / "preview.wav")
            return 0
        if args.preview_text or args.preview_output:
            if not (args.engine == "qwen" and args.model and args.reference and args.preview_text
                    and args.preview_output and args.work_dir):
                parser.error("Voice preview requires Qwen, a sample, text, an output and a working directory.")
            text = args.preview_text.read_text(encoding="utf-8-sig").strip()
            if not text or len(text) > 1200:
                raise ValueError("Enter a preview phrase of up to 1200 characters.")
            if args.preview_output.exists():
                raise FileExistsError()
            ffmpeg = [args.ffmpeg, "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-protocol_whitelist", "file"]
            speak = prepare_voice(args, args.work_dir, ffmpeg, args.preview_language, preview=True)
            speak(text, args.preview_output)
            return 0
        if not args.media or not args.srt or not (args.model or args.voice):
            parser.error("Supply --media, --srt and --model (or --voice for a custom Piper voice)")
        if args.piper and (args.engine != "piper" or not args.voice):
            parser.error("--piper requires the Piper engine and --voice")
        if args.engine == "qwen" and not args.reference:
            parser.error("Qwen3-TTS requires --reference")
        export(args)
    except (OSError, ValueError, KeyError, EOFError, ImportError, RuntimeError, wave.Error, subprocess.CalledProcessError) as error:
        # External tools may put private text and paths in stderr. Do not copy their output.
        if isinstance(error, ValueError):
            print(str(error), file=sys.stderr)
        elif isinstance(error, FileExistsError):
            print("An output already exists.", file=sys.stderr)
        else:
            print("Dubbing failed. Check the media, local tools and model.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
