"""Record an optional voice reference with FFmpeg and a Pulse-compatible microphone."""

import json
import shutil
import subprocess
import threading
import time
import wave
from uuid import uuid4
from pathlib import Path

from gi.repository import GLib, Gtk

from modal_dialog import StudioDialog


def calibration_dir():
    return Path(GLib.get_user_runtime_dir()) / "studio-controls" / "voice-calibration"


class VoiceSampleDialog:
    def __init__(self, owner, tr, selected, closed):
        self.tr = tr
        self.directory = calibration_dir()
        self.selected = selected
        self.closed = closed
        self.process = None
        self.path = None
        self.poll_timer = None
        self.disposed = False
        self.sources = []
        self.ffmpeg = shutil.which("ffmpeg")
        self.dialog = StudioDialog(owner, tr("Record a voice sample"))
        area = self.dialog.get_content_area()
        guidance = "Aim for 10–20 seconds of clean speech. Use at least 3 seconds. The voice model uses up to 30 seconds."
        area.append(Gtk.Label(label=tr(guidance), xalign=0, wrap=True))
        area.append(Gtk.Label(label=tr("Microphone"), xalign=0))
        self.microphone = Gtk.DropDown()
        self.microphone.update_property([Gtk.AccessibleProperty.LABEL], [tr("Microphone")])
        area.append(self.microphone)
        buttons = Gtk.Box(spacing=8)
        area.append(buttons)
        self.start_button = Gtk.Button(label=tr("Start sample recording"), sensitive=False)
        self.stop_button = Gtk.Button(label=tr("Stop sample recording"), sensitive=False)
        buttons.append(self.start_button)
        buttons.append(self.stop_button)
        self.start_button.connect("clicked", self.start)
        self.stop_button.connect("clicked", self.stop)
        self.progress = Gtk.ProgressBar(show_text=True, text="0.0 / 30 s")
        area.append(self.progress)
        self.status = Gtk.Label(label=tr("Finding microphones…"), xalign=0, wrap=True)
        area.append(self.status)
        self.use = self.dialog.add_button(tr("Use sample"), Gtk.ResponseType.ACCEPT)
        self.use.set_sensitive(False)
        self.dialog.add_button(tr("Cancel"), Gtk.ResponseType.CANCEL)
        self.dialog.connect("response", self.response)
        self.dialog.connect("close-request", self.close)
        self.dialog.present()
        threading.Thread(target=self.find_sources, name="voice-sample-devices", daemon=True).start()

    def find_sources(self):
        pactl = shutil.which("pactl")
        sources = []
        if not pactl or not self.ffmpeg:
            message = "Recording a voice sample requires system FFmpeg and pactl."
        else:
            try:
                result = subprocess.run([pactl, "--format=json", "list", "sources"], capture_output=True,
                                        text=True, encoding="utf-8", check=True, timeout=5)
                for source in json.loads(result.stdout):
                    name = source["name"]
                    if not name.endswith(".monitor"):
                        sources.append((name, source.get("description") or name))
                message = "Ready to record your voice." if sources else "No microphone is available."
            except (OSError, subprocess.SubprocessError, ValueError, TypeError, KeyError):
                message = "Could not list microphones. Check PulseAudio or PipeWire audio."
        GLib.idle_add(self.show_sources, sources, message)

    def show_sources(self, sources, message):
        if not self.disposed:
            self.sources = sources
            self.microphone.set_model(Gtk.StringList.new([label for _, label in sources]))
            if sources:
                self.microphone.set_selected(0)
            self.start_button.set_sensitive(bool(sources))
            self.status.set_label(self.tr(message))
        return GLib.SOURCE_REMOVE

    def start(self, *_):
        index = self.microphone.get_selected()
        if self.process is not None or index >= len(self.sources):
            return
        self.discard()
        self.use.set_sensitive(False)
        self.path = self.directory / f"voice-{uuid4().hex}.wav"
        try:
            self.directory.mkdir(mode=0o700, parents=True, exist_ok=True)
            self.process = subprocess.Popen(
                [self.ffmpeg, "-hide_banner", "-loglevel", "error", "-n", "-f", "pulse", "-i",
                 self.sources[index][0], "-t", "30", "-ac", "1", "-ar", "24000", "-c:a", "pcm_s16le", str(self.path)],
                stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
            )
        except OSError:
            self.discard()
            self.status.set_label(self.tr("Could not start sample recording."))
            return
        self.started = time.monotonic()
        self.stop_deadline = None
        self.microphone.set_sensitive(False)
        self.start_button.set_sensitive(False)
        self.stop_button.set_sensitive(True)
        self.status.set_label(self.tr("Recording your voice…"))
        self.poll_timer = GLib.timeout_add(100, self.poll)

    def stop(self, *_):
        if self.process is not None and self.process.poll() is None:
            try:
                self.process.stdin.write(b"q\n")
                self.process.stdin.flush()
            except OSError:
                pass
            self.stop_deadline = time.monotonic() + 3
        self.stop_button.set_sensitive(False)

    def poll(self):
        now = time.monotonic()
        age = min(30.0, now - self.started)
        self.progress.set_fraction(age / 30)
        self.progress.set_text(f"{age:.1f} / 30 s")
        if self.process.poll() is None:
            if self.stop_deadline is not None and now >= self.stop_deadline:
                self.process.kill()
            elif age >= 30 and self.stop_deadline is None:
                self.stop()
            return GLib.SOURCE_CONTINUE
        code = self.process.returncode
        self.process.stdin.close()
        self.process = None
        self.poll_timer = None
        self.microphone.set_sensitive(True)
        self.start_button.set_sensitive(True)
        self.stop_button.set_sensitive(False)
        try:
            with wave.open(str(self.path), "rb") as sample:
                duration = sample.getnframes() / sample.getframerate()
        except (OSError, EOFError, wave.Error):
            duration = 0
        valid = code == 0 and duration >= 3
        self.use.set_sensitive(valid)
        self.progress.set_fraction(min(duration / 30, 1))
        self.progress.set_text(f"{duration:.1f} / 30 s")
        if valid:
            self.status.set_label(self.tr("Sample ready."))
        else:
            self.discard()
            self.status.set_label(self.tr("Could not save the sample." if code else "Record at least 3 seconds."))
        return GLib.SOURCE_REMOVE

    def discard(self):
        if self.path:
            self.path.unlink(missing_ok=True)
            self.path = None

    def response(self, _, response):
        if response == Gtk.ResponseType.ACCEPT and self.use.get_sensitive():
            path, self.path = self.path, None
            self.selected(str(path))
        self.close()

    def close(self, *_):
        self.disposed = True
        if self.poll_timer is not None:
            GLib.source_remove(self.poll_timer)
        if self.process is not None:
            process, path = self.process, self.path
            self.path = None
            process.kill()

            def reap():
                with process:
                    pass
                path.unlink(missing_ok=True)

            threading.Thread(target=reap, daemon=True).start()
        self.discard()
        self.dialog.destroy()
        self.closed()
        return True
