"""Native GTK controls for subtitling a completed recording."""

import json
import os
import shutil
import stat
import threading
from concurrent.futures import CancelledError
from pathlib import Path
from types import SimpleNamespace
from uuid import uuid4

import gi

gi.require_version("Gtk", "4.0")
from gi.repository import Gio, GLib, Gtk  # noqa: E402

from lab_titles import atomic_bytes
from localization import CODES, LANGUAGES, preference_path
from modal_dialog import PROGRESS_DIALOG_HEIGHT, StudioDialog, choose_local_file
from subtitle_jobs import DEFAULTS, DUB_PROFILES, SubtitleJob, dub_ready, translation_targets, translation_tools_ready
from studio_paths import user_data_home
from subtitle_speech import component_dir, installed, usable
from voice_sample import VoiceSampleDialog, calibration_dir

HARDWARE = (("cpu", "CPU"), ("amd", "AMD GPU (Vulkan)"), ("intel", "Intel GPU (Vulkan)"),
            ("cuda", "NVIDIA GPU (CUDA)"), ("custom", "Existing tools"))
MODES = (("codex", "Original SRT for Codex"), ("argos", "Argos Translate (offline)"),
         ("ollama", "Ollama (local language model)"))
OLLAMA_MODELS = (
    ("qwen2.5:3b", "1.9 GB", 8),
    ("gemma3:4b", "3.4 GB", 12),
    ("qwen2.5:7b", "4.7 GB", 16),
    ("qwen2.5:14b", "9.0 GB", 24),
)
PREVIEW_LANGUAGES = ("Auto", "English", "Italian", "German", "French", "Spanish",
                     "Portuguese", "Russian", "Chinese", "Japanese", "Korean")
PREVIEW_PHRASES = (
    "Hi, I’m Umbi. Welcome to my lab. Come on in, I’ve got something to show you.",
    "Hi, I’m Umbi. Welcome to my lab. Come on in, I’ve got something to show you.",
    "Ciao, sono Umbi. Benvenuti nel mio laboratorio. Venite, ho qualcosa da farvi vedere.",
    "Hallo, ich bin Umbi. Willkommen in meinem Labor. Kommt rein, ich möchte euch etwas zeigen.",
    "Salut, c’est Umbi. Bienvenue dans mon labo. Entrez, j’ai quelque chose à vous montrer.",
    "Hola, soy Umbi. Bienvenidos a mi laboratorio. Pasen, tengo algo que mostrarles.",
    "Olá, sou o Umbi. Bem-vindos ao meu laboratório. Entrem, tenho algo para mostrar.",
    "Привет, я Умби. Добро пожаловать в мою лабораторию. Заходите, я хочу вам кое-что показать.",
    "大家好，我是 Umbi。欢迎来到我的实验室。进来吧，我有东西想给你们看。",
    "こんにちは、ウンビです。私のラボへようこそ。どうぞ、お見せしたいものがあります。",
    "안녕하세요, 움비입니다. 제 실험실에 오신 걸 환영합니다. 들어오세요. 보여드릴 게 있어요.",
)


def system_ram_gib():
    try:
        return os.sysconf("SC_PHYS_PAGES") * os.sysconf("SC_PAGE_SIZE") / (1024 ** 3)
    except (OSError, ValueError):
        return 0


def format_download_bytes(size):
    for unit, divisor in (("GiB", 1 << 30), ("MiB", 1 << 20), ("KiB", 1 << 10)):
        if size >= divisor:
            return f"{size / divisor:.2f}".rstrip("0").rstrip(".") + f" {unit}"
    return f"{size} B"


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
        self.voice_dialog = None
        self.voice_sample = ""
        self.calibration_path = calibration_dir() / "reference.json"
        self.closing = False
        self.cleaning = False
        self.refresh_storage_sizes = None
        self.storage_scan = None
        self.ram_gib = system_ram_gib()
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
                             ("track", range(1, 7)), ("dub_profile", dict(DUB_PROFILES))):
            if self.prefs[key] not in allowed:
                self.prefs[key] = DEFAULTS[key]
        self.prefs["targets"] = [code for code in CODES if code in self.prefs["targets"] and code != self.prefs["language"]]
        self.body = column()
        self.body.append(self.post_production_guide())
        self.body.append(self.storage_panel())
        self.settings = column()
        self.body.append(self.settings)
        columns = Gtk.FlowBox(selection_mode=Gtk.SelectionMode.NONE, homogeneous=True,
                              min_children_per_line=1, max_children_per_line=2,
                              column_spacing=16, row_spacing=12, activate_on_single_click=False)
        self.settings.append(columns)
        left, right = column(), column()
        for section in (left, right):
            section.set_size_request(340, -1)
            section.set_valign(Gtk.Align.START)
            columns.append(section)
        self.media_label = self.label("")
        self.media_label.skip_localization = True
        self.media_label.set_selectable(True)
        left.append(self.media_label)
        row = self.row(left)
        self.button(row, "Choose recording…", self.pick_media, "Select a video or audio file to transcribe.")
        self.last = self.button(row, "Use last saved recording", self.use_last, "Use the file from the most recent confirmed OBS stop.")
        self.dropdown(left, "Spoken language", "language", (("auto", "Detect automatically"), *LANGUAGES))
        self.dropdown(left, "Audio track", "track", tuple((i, str(i)) for i in range(1, 7)))
        self.format = self.dropdown(left, "Subtitle format", "format", (("srt", "SRT"), ("vtt", "WebVTT")))
        self.dropdown(right, "Translation method", "translation", MODES)
        self.route_help = self.label("")
        right.append(self.route_help)
        self.target_group = column()
        self.target_group.append(self.label("Translation languages"))
        right.append(self.target_group)
        grid = Gtk.Grid(column_spacing=12, row_spacing=4)
        self.target_group.append(grid)
        self.targets = {}
        for index, (code, text) in enumerate(LANGUAGES):
            check = Gtk.CheckButton(label=text, active=code in self.prefs["targets"])
            check.connect("toggled", self.target_changed, code)
            grid.attach(check, index % 2, index // 2, 1, 1)
            self.targets[code] = check
        self.ollama = column()
        right.append(self.ollama)
        self.build_ollama_options()
        self.dropdown(left, "Speech recognition hardware", "hardware", HARDWARE)
        self.hardware_help = self.label("")
        left.append(self.hardware_help)
        self.manual = Gtk.Expander(label="Local tools and model")
        left.append(self.manual)
        tools = column()
        self.manual.set_child(tools)
        for name, key in (("Whisper executable", "engine"), ("FFmpeg executable", "ffmpeg"), ("Whisper model", "model")):
            self.entry(tools, name, key, browse=True)
        self.check(right, "Generate a synced English audio track", "dub_enabled")
        self.dub_options = column()
        right.append(self.dub_options)
        self.dropdown(self.dub_options, "English voice profile", "dub_profile", DUB_PROFILES)
        self.dub_help = self.label("")
        self.dub_options.append(self.dub_help)
        self.sample_options = column()
        self.dub_options.append(self.sample_options)
        self.sample_name = self.label("")
        self.sample_name.skip_localization = True
        self.sample_options.append(self.sample_name)
        sample_actions = self.row(self.sample_options)
        self.button(sample_actions, "Choose voice sample…",
                    lambda *_: self.choose("Choose voice sample…", self.set_voice_sample),
                    "Choose a local sample with 10–20 seconds of clean speech.")
        self.button(sample_actions, "Record a voice sample", self.record_voice_sample,
                    "Record 10–20 seconds of clean speech using a microphone.")
        self.button(sample_actions, "Preview my voice", self.preview_voice,
                    "Use the saved sample to synthesize a phrase in the selected language with Qwen.")
        self.sample_transcript = Gtk.Entry()
        self.panel.localizer.accessible(self.sample_transcript, "Sample transcript (optional)")
        self.sample_options.append(self.label("Sample transcript (optional)"))
        self.sample_options.append(self.sample_transcript)
        self.entry(self.dub_options, "Keep original audio ranges (seconds)", "dub_ranges",
                   placeholder="0-35,255-287")
        self.check(self.dub_options, "Also export a video with both audio tracks", "dub_video")
        actions = self.row(left)
        self.install = self.button(actions, "Download and install", lambda *_: self.start(True),
                                   "Install the selected speech engine, translation models and English voice profile.")
        self.button(actions, "Check hardware", self.check_hardware,
                    "Check memory, available disk space and the selected speech tools.")
        self.nuke = self.button(actions, "Nuke all", self.clean_managed_ai,
                                "Remove managed local AI downloads so you can start with a clean setup.")
        self.hint = self.label("")
        left.append(self.hint)
        self.generate = self.button(actions, "Generate subtitles", lambda *_: self.start(False),
                                    "Save a subtitle file beside the recording.")
        self.folder = self.button(actions, "Open output folder", self.open_folder, "Open the folder containing the generated subtitle files.")
        self.cancel = self.button(actions, "Cancel", self.cancel_job, "Cancel the current download or subtitle job.")
        self.status = self.label("Could not read subtitle settings." if invalid_prefs else "")
        left.append(self.status)
        self.restore_voice_calibration()
        self.sample_transcript.connect("changed", lambda *_: self.save_voice_calibration())
        self.progress = Gtk.ProgressBar()
        left.append(self.progress)
        self.output = self.label("")
        self.output.skip_localization = True
        self.output.set_selectable(True)
        left.append(self.output)
        self.initializing = False
        self.refresh()

    @staticmethod
    def label(text):
        return Gtk.Label(label=text, xalign=0, wrap=True)

    def post_production_guide(self):
        panel = Gtk.Expander(label="After recording")
        guide = column()
        for instruction in (
            "Stop and save the recording in OBS. Select Use last saved recording or choose the video file.",
            "Choose the main spoken language and the audio track with your voice. For a demo mainly in Italian, choose Italian and add English as a translation language.",
            "Choose a translation method. Ollama rewrites timed captions using a local language model. Argos Translate uses local language packs. Both keep the original timestamps and save a separate SRT for each language. Original SRT for Codex exports the source captions for you to share manually.",
            "Use Download and install for the selected tools, then Generate subtitles. Open the output folder and review the original and translated captions beside the recording.",
            "To make an English audio track, enable English dubbing and select a voice. Set the ranges to keep the original intro or outro. The English subtitle timing drives the separate audio file.",
        ):
            guide.append(self.label(instruction))
        panel.set_child(guide)
        return panel

    def storage_paths(self):
        root = self.panel.workflow_directory
        configured = Path(os.environ.get("OLLAMA_MODELS") or "")
        models = configured if configured.is_absolute() else Path.home() / ".ollama/models"
        return (
            ("Application files", Path(__file__).resolve().parent.parent),
            ("Studio Controls data", root),
            ("Whisper and FFmpeg downloads", component_dir("model").parent),
            ("Ollama engine download", user_data_home() / "VibeKit/StudioControls/tools/ollama"),
            ("Ollama models for this user", models),
            ("Translation model files", root / "subtitle-translation"),
            ("Voice engines and models", root / "dub-voices"),
            ("Recorded voice samples", calibration_dir()),
        )

    def storage_panel(self):
        panel = Gtk.Expander(label="Storage and paths")
        body = column()
        body.append(self.label("Voice and translation downloads can use several GB. These folders are separate from the files next to your recording."))
        body.append(self.label("Folder sizes include subfolders. Some rows overlap."))
        rows = []
        for name, path in self.storage_paths():
            row = Gtk.Box(spacing=8)
            labels = column()
            labels.set_hexpand(True)
            labels.append(self.label(name))
            value = self.label(str(path))
            value.skip_localization = True
            value.set_selectable(True)
            labels.append(value)
            row.append(labels)
            size = self.label("")
            size.set_valign(Gtk.Align.CENTER)
            row.append(size)
            rows.append((path, size))
            button = self.button(row, "Open folder", lambda _, folder=path: self.open_storage_folder(folder), str(path))
            button.set_valign(Gtk.Align.CENTER)
            body.append(row)
        body.append(self.label("If Studio Controls reuses an Ollama service, that service may store models in a different folder."))
        panel.set_child(body)

        def expanded(widget, _):
            if self.storage_scan:
                self.storage_scan.set()
            if self.closing or not widget.get_expanded():
                return
            cancelled = self.storage_scan = threading.Event()
            for _, label in rows:
                label.set_label("Calculating size…")

            def show(label, value):
                if not self.closing and not cancelled.is_set():
                    label.set_label(value)
                return GLib.SOURCE_REMOVE

            def scan():
                for path, label in rows:
                    if cancelled.is_set():
                        break
                    value = self.folder_size(path, cancelled)
                    if value is not None and not cancelled.is_set():
                        GLib.idle_add(show, label, value)

            threading.Thread(target=scan, name="storage-sizes", daemon=True).start()

        panel.connect("notify::expanded", expanded)
        self.refresh_storage_sizes = lambda: expanded(panel, None) if panel.get_expanded() else None
        return panel

    def clean_managed_ai(self, *_):
        if self.closing or self.job or self.cleaning:
            return
        tr = self.panel.localizer.text
        dialog = StudioDialog(self.panel.window, tr("Nuke all"))
        body = column()
        body.append(self.label(tr("Remove all Studio Controls downloads for local speech recognition, translation and dubbing?")))
        body.append(self.label(tr("Recordings, subtitles, voice samples and the shared Ollama model library are kept.")))
        app_root = self.panel.workflow_directory
        ollama_root = user_data_home() / "VibeKit/StudioControls"
        planned = (
            (app_root, "SubtitleTools"),
            (app_root, "subtitle-translation"),
            (app_root, "dub-voices"),
            (ollama_root, "tools/ollama"),
        )
        for root, relative in planned:
            path = self.label(str(root / relative))
            path.set_selectable(True)
            body.append(path)
        dialog.get_content_area().append(body)
        cancel = dialog.add_button(tr("Cancel"), Gtk.ResponseType.CANCEL)
        remove = dialog.add_button(tr("Remove downloads"), Gtk.ResponseType.OK)
        remove.add_css_class("destructive-action")
        dialog.set_default_response(Gtk.ResponseType.CANCEL)
        feedback = self.label("")
        body.append(feedback)

        def finish(removed, failures):
            self.cleaning = False
            if self.closing:
                return GLib.SOURCE_REMOVE
            result = ("Some local AI downloads could not be removed." if failures else
                      "Local AI downloads removed." if removed else "No managed AI downloads to remove.")
            self.status.set_label(result)
            self.refresh()
            self.refresh_storage_sizes()
            if failures:
                feedback.set_label(tr(result) + "\n" + "\n".join(str(path) for path in failures))
                cancel.set_sensitive(True)
            else:
                dialog.destroy()
            return GLib.SOURCE_REMOVE

        def worker():
            count, failed = 0, []
            for root, relative in planned:
                if self.closing:
                    break
                path = root / relative
                try:
                    if not path.is_relative_to(root) or not path.is_absolute():
                        raise ValueError("Invalid managed folder")
                    for item in (path, *path.parents):
                        mode = item.lstat().st_mode
                        if not stat.S_ISDIR(mode):
                            raise ValueError("Redirected managed folder")
                    shutil.rmtree(path)
                    count += 1
                except FileNotFoundError:
                    continue
                except (OSError, ValueError):
                    failed.append(path)
            GLib.idle_add(finish, count, failed)

        def confirm(window, response):
            if self.cleaning:
                return
            if response != Gtk.ResponseType.OK:
                window.destroy()
                return
            if self.job or self.closing:
                return
            self.cleaning = True
            remove.set_sensitive(False)
            cancel.set_sensitive(False)
            feedback.set_label(tr("Removing local AI downloads…"))
            self.refresh()
            threading.Thread(target=worker, name="clean-local-ai", daemon=True).start()

        dialog.connect("response", confirm)
        dialog.connect("close-request", lambda *_: self.cleaning)
        dialog.present()

    @staticmethod
    def folder_size(path, cancelled):
        try:
            path.stat()
        except FileNotFoundError:
            return "Folder not created"
        except OSError:
            return "Size unavailable"
        total = 0
        pending = [path]
        try:
            while pending:
                with os.scandir(pending.pop()) as entries:
                    for entry in entries:
                        if cancelled.is_set():
                            return None
                        if entry.is_dir(follow_symlinks=False):
                            pending.append(entry.path)
                        elif entry.is_file(follow_symlinks=False):
                            total += entry.stat(follow_symlinks=False).st_size
        except OSError:
            return "Size unavailable"
        for suffix, divisor in (("GiB", 1 << 30), ("MiB", 1 << 20), ("KiB", 1 << 10)):
            if total >= divisor:
                return f"{total / divisor:.2f}".rstrip("0").rstrip(".") + f" {suffix}"
        return f"{total} B"

    def open_storage_folder(self, path):
        if not path.is_dir():
            self.status.set_label("This folder has not been created yet.")
            return
        try:
            Gio.AppInfo.launch_default_for_uri(path.as_uri(), None)
        except (GLib.Error, ValueError):
            self.status.set_label("Could not open the selected location.")

    def model_info(self):
        option = next((model for model in OLLAMA_MODELS if model[0] == self.prefs["ollama"]), None)
        if option is None:
            return True, "Custom models must already be installed in Ollama."
        fits = self.ram_gib >= option[2] * 0.95
        return fits, ("Suitable for this computer's RAM." if fits else "This model exceeds the recommended RAM budget.")

    def build_ollama_options(self):
        options = [model[0] for model in OLLAMA_MODELS]
        index = options.index(self.prefs["ollama"]) if self.prefs["ollama"] in options else len(options)
        choices = self.panel.localizer.dropdown([f"{tag} · {size}" for tag, size, _ in OLLAMA_MODELS] + ["Custom model"])
        choices.set_selected(index)
        choices.set_halign(Gtk.Align.START)
        self.panel.localizer.accessible(choices, "Ollama model")
        self.ollama.append(self.label("Ollama model"))
        self.ollama.append(choices)
        self.custom_model = column()
        self.ollama.append(self.custom_model)
        custom_input = self.entry(self.custom_model, "Custom model", "ollama",
                                  initial="" if index < len(options) else self.prefs["ollama"])
        self.custom_model.set_visible(index == len(options))
        self.ollama_info = self.label("")
        self.ollama.append(self.ollama_info)

        def selected(widget, _):
            current = widget.get_selected()
            if current > len(options):
                return
            self.custom_model.set_visible(current == len(options))
            self.prefs["ollama"] = options[current] if current < len(options) else custom_input.get_text().strip()
            self.changed()

        choices.connect("notify::selected", selected)

    def check_hardware(self, *_):
        from ctypes.util import find_library

        tr = self.panel.localizer.text
        dialog = StudioDialog(self.panel.window, tr("Check hardware"))
        area = dialog.get_content_area()
        area.append(self.label(f"{tr('System RAM')} · {self.ram_gib:.1f} GiB"))
        hardware = self.prefs["hardware"]
        library = "cuda" if hardware == "cuda" else "vulkan" if hardware in ("amd", "intel") else None
        area.append(self.label(f"{dict(HARDWARE)[hardware]} · {tr('Backend detected' if not library or find_library(library) else 'Backend unavailable')}"))
        ready = usable(installed(SimpleNamespace(**self.prefs)))
        area.append(self.label(tr("Speech tools and model are installed." if ready else "Speech tools or model are missing.")))
        for label, path in (item for item in self.storage_paths() if item[0] in ("Studio Controls data", "Ollama models for this user")):
            folder = next((candidate for candidate in (path, *path.parents) if candidate.is_dir()), None)
            if folder is None:
                continue
            try:
                free = shutil.disk_usage(folder).free / (1024 ** 3)
                area.append(self.label(f"{tr(label)} · {free:.1f} GiB {tr('free')}"))
            except OSError:
                pass
        if self.prefs["translation"] == "ollama":
            area.append(self.label(f"{self.prefs['ollama']} · {tr(self.model_info()[1])}"))
        area.append(self.label(tr("This checks installed tools and RAM. Actual GPU memory use depends on Ollama and your driver.")))
        dialog.add_button(tr("Close"), Gtk.ResponseType.CLOSE)
        dialog.connect("response", lambda window, _: window.destroy())
        dialog.present()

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

    def check(self, parent, label, key):
        control = Gtk.CheckButton(label=label, active=self.prefs[key])
        parent.append(control)

        def toggled(widget):
            self.prefs[key] = widget.get_active()
            self.changed()

        control.connect("toggled", toggled)

    def entry(self, parent, label, key, browse=False, placeholder=None, initial=None):
        entry = Gtk.Entry()
        entry.set_text(self.prefs[key] if initial is None else initial)
        if placeholder:
            entry.set_placeholder_text(placeholder)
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
        return entry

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
        targets = translation_targets(prefs)
        dub = prefs["dub_enabled"]
        profile = prefs["dub_profile"]
        forced_srt = mode == "codex" or bool(targets) or dub
        self.initializing = True
        try:
            self.format.set_sensitive(not forced_srt)
            self.format.set_selected(0 if forced_srt or prefs["format"] == "srt" else 1)
            for code, check in self.targets.items():
                required = dub and code == "en" and source != "en"
                check.set_sensitive(code != source and not required)
                check.set_active(code in prefs["targets"] or required)
        finally:
            self.initializing = False
        self.target_group.set_visible(mode != "codex")
        self.ollama.set_visible(mode == "ollama")
        model_fits, model_info = self.model_info()
        self.ollama_info.set_label(model_info)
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
        self.dub_options.set_visible(dub)
        self.sample_options.set_visible(profile == "qwen")
        self.dub_help.set_label({
            "piper": "Downloads the Piper runtime and a small English voice. Runs on the CPU.",
            "kokoro": "Downloads the Kokoro runtime and two voice model files. Runs on the CPU.",
            "qwen": "Downloads PyTorch with CUDA and Qwen3-TTS 1.7B. Requires several GB of storage and a voice sample.",
        }[profile])
        source_ok = (not targets and not dub) or source != "auto"
        local_translation = not dub or source == "en" or mode != "codex"
        model_ok = not targets or mode != "ollama" or bool(prefs["ollama"]) and model_fits
        speech_ready = usable(installed(SimpleNamespace(**prefs)))
        translation_ready = not targets or mode != "argos" or (
            source_ok and translation_tools_ready(self.panel.workflow_directory, source, targets))
        voice_ready = not dub or dub_ready(self.panel.workflow_directory, profile)
        sample_ready = not dub or profile != "qwen" or bool(self.voice_sample)
        audio_tools_ready = not dub or bool(shutil.which("ffprobe"))
        self.hint.set_label("Choose the spoken language to enable translations." if not source_ok else
                            "Choose a local translation method to create an English dub." if not local_translation else
                            ("Enter an Ollama model tag." if not prefs["ollama"] else model_info) if not model_ok else
                            "Download and install this hardware package before generating subtitles."
                            if not speech_ready and hardware != "custom" else
                            "Download and install the models for the selected translation languages." if not translation_ready else
                            "English dubbing requires ffprobe from the system FFmpeg package." if not audio_tools_ready else
                            "Download and install the selected voice profile first." if not voice_ready else
                            "Choose or record a voice sample." if not sample_ready else "")
        idle = self.job is None and not self.cleaning
        self.settings.set_sensitive(idle)
        self.install.set_sensitive(idle and source_ok and model_ok and (hardware != "custom" or bool(targets) or dub))
        self.generate.set_sensitive(idle and source_ok and model_ok and local_translation and speech_ready
                                    and translation_ready and voice_ready and sample_ready and audio_tools_ready
                                    and bool(self.media))
        self.last.set_sensitive(bool(prefs["last_recording"]))
        self.folder.set_visible(bool(self.files))
        self.nuke.set_sensitive(idle)
        self.progress.set_visible(self.job is not None)
        self.cancel.set_visible(self.job is not None)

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

    def set_voice_sample(self, filename):
        self.voice_sample = filename
        self.sample_name.set_label(Path(filename).name)
        self.save_voice_calibration()
        self.refresh()

    def restore_voice_calibration(self):
        try:
            data = json.loads(self.calibration_path.read_text(encoding="utf-8"))
            sample = data["sample"]
            if isinstance(sample, str) and sample and Path(sample).is_file():
                self.voice_sample = sample
                self.sample_name.set_label(Path(sample).name)
            if isinstance(data["transcript"], str):
                self.sample_transcript.set_text(data["transcript"])
        except FileNotFoundError:
            pass
        except (OSError, ValueError, TypeError, KeyError):
            self.status.set_label(self.panel.localizer.text("Could not read the voice calibration."))

    def save_voice_calibration(self):
        data = dict(sample=self.voice_sample, transcript=self.sample_transcript.get_text())
        try:
            atomic_bytes(self.calibration_path, json.dumps(data, ensure_ascii=False).encode("utf-8"))
        except OSError:
            self.status.set_label(self.panel.localizer.text("Could not save the voice calibration."))

    def record_voice_sample(self, *_):
        self.voice_dialog = VoiceSampleDialog(self.panel.window, self.panel.localizer.text,
                                              self.set_voice_sample,
                                              lambda: setattr(self, "voice_dialog", None))

    def preview_voice(self, *_):
        if self.job:
            return
        tr = self.panel.localizer.text
        directory = self.panel.workflow_directory
        sample = self.voice_sample
        ffmpeg = installed(SimpleNamespace(**self.prefs))[2]
        if not sample or not Path(sample).is_file() or not ffmpeg or not dub_ready(directory, "qwen"):
            self.status.set_label(tr("Install Qwen and FFmpeg, then choose or record a voice sample."))
            return

        transcript = self.sample_transcript.get_text()
        dialog = StudioDialog(self.panel.window, tr("Preview my voice"), height=580)
        content = dialog.get_content_area()
        status = self.label("")
        content.append(status)
        progress = Gtk.ProgressBar(visible=False)
        content.append(progress)
        content.append(self.label(tr("Preview language")))
        language = Gtk.DropDown.new_from_strings([tr(name) for name in PREVIEW_LANGUAGES])
        spoken = dict(LANGUAGES).get(self.prefs["language"], "Auto")
        language.set_selected(PREVIEW_LANGUAGES.index(spoken) if spoken in PREVIEW_LANGUAGES else 0)
        content.append(language)
        content.append(self.label(tr("Preview phrase")))
        content.append(self.label(tr("A test phrase is provided in the selected language. You can edit it.")))
        phrase = Gtk.Entry(max_length=1200)
        def update_phrase(*_):
            phrase.set_text(PREVIEW_PHRASES[language.get_selected()])
        language.connect("notify::selected", update_phrase)
        update_phrase()
        content.append(phrase)
        stream = Gtk.MediaFile()
        controls = Gtk.MediaControls(media_stream=stream, visible=False)
        content.append(controls)
        actions = self.row(content)
        actions.set_visible(False)
        dialog.add_button(tr("Close"), Gtk.ResponseType.CLOSE)
        generate = dialog.add_button(tr("Generate preview"), Gtk.ResponseType.APPLY)
        job = None
        dismissed = False
        playback = None
        phase = ""
        started = 0

        def pulse():
            if dismissed or job is None:
                return GLib.SOURCE_REMOVE
            seconds = (GLib.get_monotonic_time() - started) // 1000000
            status.set_label(f"{tr(phase)} · {seconds // 60:02}:{seconds % 60:02}")
            progress.pulse()
            return GLib.SOURCE_CONTINUE

        def next_phase(message):
            nonlocal phase
            phase = message
            return GLib.SOURCE_REMOVE

        def replay(*_):
            if stream.is_seekable():
                stream.seek(0)
                stream.play()

        def save_wav(*_):
            if playback is None:
                return
            source = Gio.File.new_for_path(str(playback))
            picker = Gtk.FileChooserNative.new(tr("Save WAV…"), dialog, Gtk.FileChooserAction.SAVE, tr("Save"), tr("Cancel"))
            picker.set_current_name("voice-preview.wav")

            def finish(chooser, response):
                try:
                    if not dismissed and response == Gtk.ResponseType.ACCEPT and (target := chooser.get_file()):
                        source.copy(target, Gio.FileCopyFlags.OVERWRITE, None, None)
                        status.set_label(tr("Voice preview saved."))
                except GLib.Error:
                    status.set_label(tr("Could not save the voice preview."))
                finally:
                    chooser.destroy()

            picker.connect("response", finish)
            picker.show()

        self.button(actions, "Replay", replay, "Play the voice preview again.")
        self.button(actions, "Save WAV…", save_wav, "Save the generated voice preview as a WAV file.")

        def update(*_):
            generate.set_sensitive(job is None and bool(phrase.get_text().strip()))

        def complete(output, success):
            nonlocal job, playback
            if self.job is job:
                self.job = None
            job = None
            progress.set_visible(False)
            if dismissed or self.closing or not success:
                output.unlink(missing_ok=True)
            if self.closing:
                return
            self.refresh()
            if dismissed:
                return
            if success:
                previous = playback
                playback = output
                stream.set_filename(str(output))
                if previous is not None:
                    previous.unlink(missing_ok=True)
                controls.set_visible(True)
                actions.set_visible(True)
                stream.play()
            status.set_label(tr("Voice preview ready." if success else "Could not synthesize the voice preview."))
            update()

        def respond(_, response):
            nonlocal job, dismissed, phase, started
            if response != Gtk.ResponseType.APPLY:
                dismissed = True
                if job:
                    job.cancel()
                stream.pause()
                stream.clear()
                if playback is not None:
                    playback.unlink(missing_ok=True)
                dialog.destroy()
                return
            if job:
                return
            output = calibration_dir() / f"preview-{uuid4().hex}.wav"
            text = phrase.get_text()
            selected = PREVIEW_LANGUAGES[language.get_selected()]
            job = SubtitleJob(directory, lambda message: GLib.idle_add(next_phase, message),
                              lambda *_: None, lambda *_: None)
            self.job = job
            current_job = job
            stream.pause()
            phase = "Preparing the voice sample…"
            started = GLib.get_monotonic_time()
            progress.set_visible(True)
            pulse()
            GLib.timeout_add(350, pulse)
            update()

            def worker():
                success = False
                try:
                    output.parent.mkdir(parents=True, exist_ok=True)
                    current_job.preview_voice(sample, transcript, text, selected, ffmpeg, output)
                    success = True
                except (OSError, ValueError, CancelledError):
                    pass
                GLib.idle_add(complete, output, success)

            threading.Thread(target=worker, name="voice-preview", daemon=True).start()

        phrase.connect("changed", update)
        dialog.connect("response", respond)
        update()
        dialog.present()

    def choose(self, label, selected):
        def apply(path):
            if not self.closing:
                selected(path)

        choose_local_file(self.panel.window, self.panel.localizer.text, label, apply)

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
        if self.job or self.cleaning or self.closing:
            return
        prefs = dict(self.prefs, targets=list(self.prefs["targets"]), dub_sample=self.voice_sample,
                     dub_transcript=self.sample_transcript.get_text().strip())
        media = self.media
        tr = self.panel.localizer.text
        dialog = StudioDialog(self.panel.window, tr("Download and install" if install else "Post-production"),
                              height=PROGRESS_DIALOG_HEIGHT)
        dialog_status = self.label(tr("Preparing…"))
        dialog_progress = Gtk.ProgressBar()
        dialog.get_content_area().append(dialog_status)
        dialog.get_content_area().append(dialog_progress)
        cancel = dialog.add_button(tr("Cancel"), Gtk.ResponseType.CANCEL)
        def cancel_from_dialog(*_):
            self.cancel_job()
            cancel.set_sensitive(False)
            dialog_status.set_label(tr("Cancelling…"))
            return True

        dialog.connect("response", cancel_from_dialog)
        dialog.connect("close-request", cancel_from_dialog)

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
            dialog_status.set_label(tr(text))

        def fraction(value):
            self.known_progress = value >= 0
            if self.known_progress:
                amount = min(1.0, max(0.0, value / 100))
                self.progress.set_fraction(amount)
                dialog_progress.set_fraction(amount)

        def downloading(name, received, total):
            if total is None:
                text = tr("Downloading {0} · {1} received").format(name, format_download_bytes(received))
                self.known_progress = False
            else:
                percent = min(100, received * 100 / total) if total else 100
                if percent >= 100:
                    self.known_progress = False
                    text = tr("Downloaded {0} · {1}. Preparing the next step…").format(name, format_download_bytes(received))
                else:
                    fraction(percent)
                    text = tr("Downloading {0} · {1}% · {2} / {3}").format(
                        name, f"{percent:.1f}", format_download_bytes(received), format_download_bytes(total))
            self.status.set_label(text)
            dialog_status.set_label(text)

        job = SubtitleJob(self.panel.workflow_directory,
                          lambda text: dispatch(stage, text),
                          lambda value: dispatch(fraction, value),
                          lambda *file: dispatch(publish, *file),
                          lambda *file: dispatch(downloading, *file))
        self.job = job
        if not install:
            self.files.clear()
            self.show_results()
        self.progress.set_fraction(0)
        self.known_progress = False

        def pulse():
            if not self.known_progress:
                self.progress.pulse()
                dialog_progress.pulse()
            return GLib.SOURCE_CONTINUE

        self.pulse_timer = GLib.timeout_add(180, pulse)
        self.cancel.set_sensitive(True)
        self.refresh()
        dialog.present()

        def finish(text):
            GLib.source_remove(self.pulse_timer)
            self.pulse_timer = None
            self.job = None
            dialog.destroy()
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
        if self.storage_scan:
            self.storage_scan.set()
        if self.voice_dialog:
            self.voice_dialog.close()
        if self.job:
            self.job.cancel()
        if self.pulse_timer:
            GLib.source_remove(self.pulse_timer)
            self.pulse_timer = None
        if self.save_timer:
            GLib.source_remove(self.save_timer)
            self.save()
