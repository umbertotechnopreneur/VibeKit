"""Apply the common sizing and backdrop to GTK modal windows."""

from gi.repository import Gtk

STANDARD_DIALOG_WIDTH = 520
STANDARD_DIALOG_HEIGHT = 440
PROGRESS_DIALOG_HEIGHT = 280
HOST_MARGIN = 56


class ModalBackdrop(Gtk.Box):
    def __init__(self, child):
        super().__init__()
        self.child = child
        child.set_hexpand(True)
        child.set_vexpand(True)
        self.append(child)
        self.modal_count = 0

    def do_snapshot(self, snapshot):
        settings = self.get_settings()
        blur = (
            self.modal_count > 0
            and settings.get_property("gtk-enable-animations")
            and "highcontrast" not in settings.get_property("gtk-theme-name").casefold()
        )
        if blur:
            snapshot.push_blur(8.0)
        try:
            self.snapshot_child(self.child, snapshot)
        finally:
            if blur:
                snapshot.pop()


class StudioDialog(Gtk.Dialog):
    def __init__(self, owner, title, height=STANDARD_DIALOG_HEIGHT):
        super().__init__(title=title, transient_for=owner, modal=True, destroy_with_parent=True, resizable=False)
        self.set_default_size(STANDARD_DIALOG_WIDTH, height)
        _configure_modal(self, owner)
        content = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        scroller = Gtk.ScrolledWindow(vexpand=True)
        scroller.set_policy(Gtk.PolicyType.NEVER, Gtk.PolicyType.AUTOMATIC)
        scroller.set_child(content)
        super().get_content_area().append(scroller)
        self.content = content
        content.set_spacing(14)
        for edge in ("top", "bottom", "start", "end"):
            getattr(content, f"set_margin_{edge}")(18)

    def get_content_area(self):
        return self.content


class StudioModalWindow(Gtk.Window):
    def __init__(self, owner, title):
        super().__init__(title=title, transient_for=owner, modal=True, destroy_with_parent=True, resizable=False)
        _configure_modal(self, owner)

    def set_content(self, content):
        self.set_child(ModalBackdrop(content))


def _configure_modal(dialog, owner):
    dialog.add_css_class("umberto-lab")
    backdrop = owner.get_child()
    active = False

    def update(visible):
        nonlocal active
        if visible and not active:
            width, height = dialog.get_default_size()
            width = width if width > 0 else STANDARD_DIALOG_WIDTH
            height = height if height > 0 else STANDARD_DIALOG_HEIGHT
            surface = owner.get_surface()
            monitor = owner.get_display().get_monitor_at_surface(surface) if surface else None
            if monitor is not None:
                geometry = monitor.get_geometry()
                width = min(width, max(1, geometry.width - HOST_MARGIN))
                height = min(height, max(1, geometry.height - HOST_MARGIN))
            dialog.set_default_size(width, height)
        if active != visible:
            active = visible
            if isinstance(backdrop, ModalBackdrop):
                backdrop.modal_count += 1 if visible else -1
                backdrop.queue_draw()

    dialog.connect("notify::visible", lambda window, _: update(window.get_visible()))
    dialog.connect("unrealize", lambda _: update(False))


def choose_local_file(owner, tr, title, selected, file_filter=None):
    chooser = Gtk.FileChooserNative.new(tr(title), owner, Gtk.FileChooserAction.OPEN, tr("Choose"), tr("Cancel"))
    if file_filter is not None:
        chooser.add_filter(file_filter)

    def finish(dialog, response):
        try:
            if response == Gtk.ResponseType.ACCEPT:
                file = dialog.get_file()
                path = file.get_path() if file else None
                if path:
                    selected(path)
        finally:
            dialog.destroy()

    chooser.connect("response", finish)
    chooser.show()
