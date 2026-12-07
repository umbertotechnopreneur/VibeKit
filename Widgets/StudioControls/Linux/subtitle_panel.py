"""Native GTK controls for subtitling a completed recording."""

import json
import threading
from concurrent.futures import CancelledError
from pathlib import Path
from types import SimpleNamespace

import gi

gi.require_version("Gtk", "4.0")
from gi.repository import Gio, GLib, Gtk  # noqa: E402

from lab_titles import atomic_bytes
from localization import CODES, LANGUAGES, preference_path
from subtitle_jobs import DEFAULTS, SubtitleJob, translation_tools_ready
from subtitle_speech import installed, usable

HARDWARE = (("cpu", "CPU"), ("amd", "AMD GPU (Vulkan)"), ("intel", "Intel GPU (Vulkan)"),
            ("cuda", "NVIDIA GPU (CUDA)"), ("custom", "Existing tools"))
MODES = (("codex", "Original SRT for Codex"), ("argos", "Argos Translate (offline)"),
         ("ollama", "Ollama (local language model)"))


def column():
    return Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=7)


class SubtitlePanel:
    def __init__(self, panel):
        self.panel = panel
        self.store = preference_path().with_name("studio-subtitles.json")
        self.prefs = DEFAULTS.copy()
        self.media = ""
        self.files = []
        self.job = None
        self.initializing = True
        self.save_timer = None
        self.pulse_timer = None
        self.known_progress = False
        self.closing = False
        invalid_prefs = False
        try:
            if self.store.exists():
                if self.store.stat().st_size > 65536:
                    raise ValueError("Subtitle preferences exceed the size limit.")
                data = json.loads(self.store.read_text(encoding="utf-8"))
                if not isinstance(data, dict):
                    raise ValueError("Invalid subtitle preferences.")
                self.prefs.update({key: data[key] for key, default in DEFAULTS.items()
                                   if key in data and type(data[key]) is type(default)})
        except (OSError, ValueError):
            invalid_prefs = True
        for key, allowed in (("hardware", dict(HARDWARE)), ("translation", dict(MODES)),
                             ("language", ("auto", *CODES)), ("format", ("srt", "vtt")),
                             ("track", range(1, 7))):
            if self.prefs[key] not in allowed:
                self.prefs[key] = DEFAULTS[key]
        self.prefs["targets"] = [code for code in CODES if code in self.prefs["targets"] and code != self.prefs["language"]]
        self.body = column()
        self.settings = column()
        self.body.append(self.settings)
        self.settings.append(self.label("Create timed subtitles from a saved recording on this computer."))
        self.media_label = self.label("")
        self.media_label.skip_localization = True
        self.media_label.set_selectable(True)
        self.settings.append(self.media_label)
        row = self.row(self.settings)
        self.button(row, "Choose recording…", self.pick_media, "Select a video or audio file to transcribe.")
        self.last = self.button(row, "Use last saved recording", self.use_last, "Use the file from the most recent confirmed OBS stop.")
        self.dropdown(self.settings, "Spoken language", "language", (("auto", "Detect automatically"), *LANGUAGES))
        self.dropdown(self.settings, "Audio track", "track", tuple((i, str(i)) for i in range(1, 7)))
        self.format = self.dropdown(self.settings, "Subtitle format", "format", (("srt", "SRT"), ("vtt", "WebVTT")))
        self.dropdown(self.settings, "Translation method", "translation", MODES)
        self.route_help = self.label("")
        self.settings.append(self.route_help)
        self.target_group = column()
        self.target_group.append(self.label("Translation languages"))
        self.settings.append(self.target_group)
        grid = Gtk.Grid(column_spacing=12, row_spacing=4)
        self.target_group.append(grid)
        self.targets = {}
        for index, (code, text) in enumerate(LANGUAGES):
            check = Gtk.CheckButton(label=text, active=code in self.prefs["targets"])
            check.connect("toggled", self.target_changed, code)
            grid.attach(check, index % 2, index // 2, 1, 1)
            self.targets[code] = check
        self.ollama = column()
        self.settings.append(self.ollama)
        self.entry(self.ollama, "Ollama model", "ollama")
        self.dropdown(self.settings, "Speech recognition hardware", "hardware", HARDWARE)
        self.hardware_help = self.label("")
        self.settings.append(self.hardware_help)
        self.manual = Gtk.Expander(label="Local tools and model")
        self.settings.append(self.manual)
        tools = column()
        self.manual.set_child(tools)
        for name, key in (("Whisper executable", "engine"), ("FFmpeg executable", "ffmpeg"), ("Whisper model", "model")):
            self.entry(tools, name, key, browse=True)
        self.install = self.button(self.settings, "Download and install", lambda *_: self.start(True),
                                   "Install the selected local speech engine and any models needed for your translation languages.")
        self.hint = self.label("")
        self.body.append(self.hint)
        actions = self.row(self.body)
        self.generate = self.button(actions, "Generate subtitles", lambda *_: self.start(False),
                                    "Save a subtitle file beside the recording.")
        self.folder = self.button(actions, "Open output folder", self.open_folder, "Open the folder containing the generated subtitle files.")
        self.cancel = self.button(actions, "Cancel", self.cancel_job, "Cancel the current download or subtitle job.")
        self.status = self.label("Could not read subtitle settings." if invalid_prefs else "")
        self.body.append(self.status)
        self.progress = Gtk.ProgressBar()
        self.body.append(self.progress)
        self.output = self.label("")
        self.output.skip_localization = True
        self.output.set_selectable(True)
        self.body.append(self.output)
        self.initializing = False
        self.refresh()

    @staticmethod
    def label(text):
        return Gtk.Label(label=text, xalign=0, wrap=True)

    @staticmethod
    def row(parent):
        row = Gtk.FlowBox(selection_mode=Gtk.SelectionMode.NONE, max_children_per_line=4,
                          column_spacing=6, row_spacing=4, homogeneous=False)
        row.set_min_children_per_line(1)
        parent.append(row)
        return row

    def button(self, parent, name, action, hint):
        button = Gtk.Button(label=name)
        button.set_halign(Gtk.Align.START)
        button.set_tooltip_text(hint)
        button.connect("clicked", action)
        parent.append(button)
        return button

    def dropdown(self, parent, label, key, options):
        values = list(dict(options))
        control = self.panel.localizer.dropdown([text for _, text in options])
        control.set_selected(values.index(self.prefs[key]))
        self.panel.localizer.accessible(control, label)
        parent.append(self.label(label))
        parent.append(control)

        def changed(widget, _prop):
            if self.initializing or widget.get_selected() >= len(values):
                return
            self.prefs[key] = values[widget.get_selected()]
            self.changed()

        control.connect("notify::selected", changed)
        return control

    def entry(self, parent, label, key, browse=False):
        entry = Gtk.Entry()
        entry.set_text(self.prefs[key])
        entry.set_hexpand(True)
        self.panel.localizer.accessible(entry, label)
        parent.append(self.label(label))
        line = Gtk.Box(spacing=6)
        parent.append(line)
        line.append(entry)
        if browse:
            self.button(line, "Browse…", lambda *_: self.choose(label, entry.set_text), label)

        def changed(widget):
            self.prefs[key] = widget.get_text().strip()
            self.changed()

        entry.connect("changed", changed)

    def target_changed(self, check, code):
        if self.initializing:
            return
        enabled = set(self.prefs["targets"])
        if check.get_active():
            enabled.add(code)
        else:
            enabled.discard(code)
        self.prefs["targets"] = [item for item in CODES if item in enabled]
        self.changed()

    def changed(self):
        if self.initializing or self.closing:
            return
        self.refresh()
        if self.save_timer:
            GLib.source_remove(self.save_timer)
        self.save_timer = GLib.timeout_add(350, self.save)

    def save(self):
        self.save_timer = None
        try:
            atomic_bytes(self.store, (json.dumps(self.prefs, ensure_ascii=False) + "\n").encode())
        except OSError:
            self.status.set_label("Could not save subtitle settings.")
        return GLib.SOURCE_REMOVE

    def refresh(self):
        prefs = self.prefs
        source = prefs["language"]
        if source in prefs["targets"]:
            prefs["targets"].remove(source)
        mode = prefs["translation"]
        targets = prefs["targets"] if mode != "codex" else []
        forced_srt = mode == "codex" or bool(targets)
        self.initializing = True
        try:
            self.format.set_sensitive(not forced_srt)
            self.format.set_selected(0 if forced_srt or prefs["format"] == "srt" else 1)
            for code, check in self.targets.items():
                check.set_sensitive(code != source)
                check.set_active(code in prefs["targets"])
        finally:
            self.initializing = False
        self.target_group.set_visible(mode != "codex")
        self.ollama.set_visible(mode == "ollama")
        self.route_help.set_label({
            "codex": "Generate the original SRT, open its folder and attach the file to your Codex chat.",
            "argos": "Keep the original subtitles and save one SRT for each translation. Translation runs locally on the CPU.",
            "ollama": "Ollama translates each selected language on this computer. Download and install prepares the local runtime and model.",
        }[mode])
        hardware = prefs["hardware"]
        self.manual.set_visible(hardware == "custom")
        self.hardware_help.set_label({
            "custom": "Use the local speech engine, model and executable paths below.",
            "cpu": "Requires x86-64 Linux and glibc 2.34 or later.",
            "amd": "Requires x86-64-v3, glibc 2.38 or later and a driver with Vulkan 1.2 support.",
            "intel": "Requires x86-64-v3, glibc 2.38 or later and a driver with Vulkan 1.2 support.",
            "cuda": "Requires a compatible 64-bit NVIDIA driver for CUDA 13.",
        }[hardware])
        source_ok = not targets or source != "auto"
        model_ok = not targets or mode != "ollama" or bool(prefs["ollama"])
        speech_ready = usable(installed(SimpleNamespace(**prefs)))
        translation_ready = not targets or mode != "argos" or (
            source_ok and translation_tools_ready(self.panel.workflow_directory, source, targets))
        self.hint.set_label("Choose the spoken language to enable translations." if not source_ok else
                            "Enter an Ollama model tag." if not model_ok else
                            "Download and install this hardware package before generating subtitles."
                            if not speech_ready and hardware != "custom" else
                            "Download and install the models for the selected translation languages." if not translation_ready else "")
        idle = self.job is None
        self.settings.set_sensitive(idle)
        self.install.set_sensitive(idle and source_ok and model_ok and (hardware != "custom" or bool(targets)))
        self.generate.set_sensitive(idle and source_ok and model_ok and speech_ready and translation_ready and bool(self.media))
        self.last.set_sensitive(bool(prefs["last_recording"]))
        self.folder.set_visible(bool(self.files))
        self.progress.set_visible(not idle)
        self.cancel.set_visible(not idle)

    def set_last_recording(self, path):
        self.prefs["last_recording"] = path
        self.changed()

    def set_media(self, path):
        self.media = path
        self.media_label.set_label(path)
        self.files.clear()
        self.status.set_label("")
        self.show_results()
        self.refresh()

    def use_last(self, *_):
        path = self.prefs["last_recording"]
        if path and Path(path).is_file():
            self.set_media(path)
        else:
            self.status.set_label("The last recording is unavailable here. Choose a local file.")

    def pick_media(self, *_):
        self.choose("Choose recording…", self.set_media)

    def choose(self, label, selected):
        text = self.panel.localizer.text
        dialog = Gtk.FileChooserNative.new(text(label), self.panel.window, Gtk.FileChooserAction.OPEN,
                                           text("Choose"), text("Cancel"))

        def finish(chooser, response):
            try:
                if not self.closing and response == Gtk.ResponseType.ACCEPT:
                    file = chooser.get_file()
                    if file and file.get_path():
                        selected(file.get_path())
            finally:
                chooser.destroy()

        dialog.connect("response", finish)
        dialog.show()

    def show_results(self):
        self.output.set_label("\n".join(
            f"{self.panel.localizer.text(role)} · {dict(LANGUAGES).get(language, language)}   {path}"
            for role, language, path in self.files))
        self.folder.set_visible(bool(self.files))

    def open_folder(self, *_):
        if not self.files:
            return
        try:
            folder = Path(self.files[-1][2]).parent
            Gio.AppInfo.launch_default_for_uri(folder.as_uri(), None)
        except (GLib.Error, ValueError):
            self.status.set_label("Could not open the selected location.")

    def cancel_job(self, *_):
        if self.job:
            self.job.cancel()
            self.cancel.set_sensitive(False)

    def start(self, install):
        if self.job or self.closing:
            return
        prefs = dict(self.prefs, targets=list(self.prefs["targets"]))
        media = self.media

        def dispatch(action, *args):
            def handle():
                if not self.closing and self.job is job:
                    action(*args)
                return GLib.SOURCE_REMOVE

            GLib.idle_add(handle)

        def publish(role, language, path):
            self.files.append((role, language, path))
            self.show_results()

        def stage(text):
            self.known_progress = False
            self.status.set_label(text)

        def fraction(value):
            self.known_progress = True
            self.progress.set_fraction(min(1.0, max(0.0, value / 100)))

        job = SubtitleJob(self.panel.workflow_directory,
                          lambda text: dispatch(stage, text),
                          lambda value: dispatch(fraction, value),
                          lambda *file: dispatch(publish, *file))
        self.job = job
        if not install:
            self.files.clear()
            self.show_results()
        self.progress.set_fraction(0)
        self.known_progress = False

        def pulse():
            if not self.known_progress:
                self.progress.pulse()
            return GLib.SOURCE_CONTINUE

        self.pulse_timer = GLib.timeout_add(180, pulse)
        self.cancel.set_sensitive(True)
        self.refresh()

        def finish(text):
            GLib.source_remove(self.pulse_timer)
            self.pulse_timer = None
            self.job = None
            self.status.set_label(text)
            self.refresh()

        def worker():
            try:
                job.run(install, media, prefs)
                message = "Subtitle tools are ready." if install else "Subtitles saved"
            except CancelledError:
                message = "Installation cancelled." if install else "Transcription cancelled."
            except ValueError as error:
                message = str(error)
            except (OSError, KeyError):
                message = "Could not install the subtitle tools." if install else "Could not generate subtitles."
            dispatch(finish, message)

        threading.Thread(target=worker, name="subtitle-job", daemon=True).start()

    def close(self):
        self.closing = True
        if self.job:
            self.job.cancel()
        if self.pulse_timer:
            GLib.source_remove(self.pulse_timer)
            self.pulse_timer = None
        if self.save_timer:
            GLib.source_remove(self.save_timer)
            self.save()
