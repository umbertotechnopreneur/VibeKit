"""Native settings, refresh coordination, and serialized-save lifecycle for the widget."""
import os
import shutil
import threading
from pathlib import Path
from zoneinfo import available_timezones
from gi.repository import Adw, Gdk, GLib, Gtk, Pango
from ui_helpers import box, text
from watchdog import record as log_event

LARGER_WIDGET_PERCENT = 15


def label_font_attributes(family):
    if not family:
        return None
    attributes = Pango.AttrList()
    attributes.insert(Pango.attr_family_new(family))
    return attributes


class SettingsUiMixin:
    def label_fonts(self):
        if not hasattr(self, "_label_fonts"):
            families = {family.get_name() for family in self.get_pango_context().list_families()}
            self._label_fonts = sorted(families, key=str.casefold)
        return self._label_fonts

    def apply_label_font(self):
        family = self.settings.get("labelFontFamily")
        if family == getattr(self, "_applied_label_font", None):
            return
        attributes = label_font_attributes(family if family and family in self.label_fonts() else None)
        for tile in self.metrics:
            tile.caption.set_attributes(attributes)
        self._applied_label_font = family

    def label_font_row(self):
        names = [None, *self.label_fonts()]
        current = self.settings.get("labelFontFamily")
        model = Gtk.StringList.new([name or "System default" for name in names])
        default_item = model.get_item(0)
        factory = Gtk.SignalListItemFactory()

        def setup(_, item):
            item.set_child(Gtk.Label(xalign=0, max_width_chars=22, ellipsize=Pango.EllipsizeMode.END))

        def bind(_, item):
            label = item.get_child()
            option = item.get_item()
            label.set_text(option.get_string())
            label.set_attributes(label_font_attributes(None if option == default_item else option.get_string()))

        def changed(row, _):
            index = row.get_selected()
            if index < len(names):
                self.update_settings(labelFontFamily=names[index])

        factory.connect("setup", setup)
        factory.connect("bind", bind)
        row = Adw.ComboRow(title="Label font", model=model, factory=factory, enable_search=True,
                           selected=names.index(current) if current in names else 0)
        row.connect("notify::selected", changed)
        return row

    def refresh(self):
        if self.closed:
            return False
        if self.exit_pending:
            return True
        if self.busy:
            self.refresh_pending = True
            return True
        self.busy = True
        revision = self.settings_revision
        if self.settings_error is None:
            self.update_menu_status("Refreshing Codex account…", warning=not self.state.get("connected", False))
        def worker():
            try:
                settings = self.backend("settings-status")
                GLib.idle_add(self.settings_loaded, settings, revision)
                state = self.backend()
            except (OSError, RuntimeError) as exc:
                settings, state = {}, {"connected": False, "status": str(exc)}
            GLib.idle_add(self.received, settings, state, revision)
        threading.Thread(target=worker, daemon=True).start()
        return True

    def settings_loaded(self, settings, revision):
        if (not self.closed and revision == self.settings_revision and not self.saving
                and self.saved_settings_revision == self.settings_revision):
            self.settings = settings["settings"]
            self.set_settings_error(settings.get("recoveryMessage"))
            self.settings_ready = True
            self.sync_pin()
            self.sync_taskbar()
            self.apply_size()
            self.fit_initial_size()
        return False

    def set_settings_error(self, error):
        self.settings_error = error
        if self.settings_status_label is not None:
            self.settings_status_label.set_text(error or "")
            self.settings_status_label.set_visible(bool(error))

    def update_settings(self, **changes):
        updated = self.settings | changes
        if updated == self.settings:
            return
        self.settings = updated
        self.settings_revision += 1
        self.queue_settings_save()
        if changes.keys() == {"windowPlacement"}:
            return
        if "codexPath" in changes or "timeZoneId" in changes:
            self.refresh_after_save = True
        if "showInTaskbar" in changes:
            self.sync_taskbar()
        if "creditBudget" in changes:
            self.update_credit_percentage(self.state, self.animations_enabled())
        fields_changed = self.apply_size()
        if self.initial_fit_done and (fields_changed or "bigSize" in changes or "labelPosition" in changes):
            self.queue_fit_height()
        elif self.initial_fit_done and "labelFontFamily" in changes and self.get_mapped():
            # Allow taller typefaces without discarding a manually enlarged window.
            surface = self.get_surface()
            self.queue_fit_height((surface.get_width(), surface.get_height()))
        self.check_alerts()

    def queue_settings_save(self):
        if self.settings_save_source:
            GLib.source_remove(self.settings_save_source)
        def save_latest():
            self.settings_save_source = 0
            self.save_async()
            return False
        self.settings_save_source = GLib.timeout_add(300, save_latest)

    def save_async(self):
        if self.settings_save_source:
            GLib.source_remove(self.settings_save_source)
            self.settings_save_source = 0
        if self.saving or self.saved_settings_revision == self.settings_revision:
            return
        self.saving = True
        settings = dict(self.settings)
        revision = self.settings_revision
        def worker():
            try:
                self.backend("save-settings", settings)
                error = None
            except (OSError, RuntimeError) as exc:
                error = str(exc)
            def done():
                self.saving = False
                if self.closed:
                    return False
                if error:
                    self.set_settings_error(error)
                    self.update_menu_status(error, warning=True)
                    log_event("settings.failed", error)
                    if revision == self.settings_revision and self.exit_pending:
                        self.exit_pending = False
                        self.allow_close = False
                        self.present()
                elif revision == self.settings_revision:
                    self.set_settings_error(None)
                    self.saved_settings_revision = revision
                    if self.exit_pending:
                        self.close()
                    elif self.refresh_after_save:
                        self.refresh_after_save = False
                        self.refresh()
                if revision != self.settings_revision:
                    self.save_async()
                return False
            GLib.idle_add(done)
        threading.Thread(target=worker, daemon=True).start()

    @staticmethod
    def add_startup_preference(parent):
        path = Path(os.environ.get("XDG_CONFIG_HOME") or Path.home() / ".config") / "autostart" / "biz.umbertogiacobbi.OpenAIUsage.desktop"
        entry = "[Desktop Entry]\nType=Application\nName=OpenAI Usage\nExec=openai-usage\nIcon=biz.umbertogiacobbi.OpenAIUsage\n"
        toggle = Adw.SwitchRow(title="Start on sign-in", use_markup=False)
        parent.add_row(toggle)
        default_subtitle = ""
        try:
            existing = path.read_text(encoding="utf-8") if path.exists() else None
        except OSError:
            existing = None
            toggle.set_sensitive(False)
        toggle.set_active(existing is not None)
        if not shutil.which("openai-usage") or (existing is not None and existing != entry):
            toggle.set_sensitive(False)
            default_subtitle = "Available for the installed widget with a managed startup entry."

        toggle.set_subtitle(default_subtitle)
        changing = False

        def change(control, _):
            nonlocal changing, existing
            if changing:
                return
            try:
                if control.get_active():
                    path.parent.mkdir(parents=True, exist_ok=True)
                    with path.open("x", encoding="utf-8") as output:
                        output.write(entry)
                    existing = entry
                elif path.read_text(encoding="utf-8") == entry:
                    path.unlink()
                    existing = None
                else:
                    raise OSError("Startup entry was modified outside the widget.")
                control.set_subtitle(default_subtitle)
            except OSError as exc:
                changing = True
                control.set_active(existing is not None)
                changing = False
                control.set_subtitle(str(exc))

        toggle.connect("notify::active", change)

    def add_credit_budget(self, fields, toggle, handler):
        budget = self.settings.get("creditBudget")
        toggle.set_sensitive(budget is not None)
        entry = Gtk.Entry(text=str(budget) if budget else "", placeholder_text="Enter credit budget",
                          input_purpose=Gtk.InputPurpose.DIGITS, halign=Gtk.Align.START, width_chars=18)
        entry.update_property([Gtk.AccessibleProperty.LABEL], ["Credit budget"])
        error = text("Enter a whole number above zero or leave blank.", "warning")
        error.set_visible(False)
        fields.append(entry)
        fields.append(error)

        def changed(*_):
            value = entry.get_text().strip()
            valid = not value or (value.isascii() and value.isdecimal() and len(value) <= 10
                                  and 0 < int(value) <= 2_147_483_647)
            error.set_visible(not valid)
            if valid:
                self.update_settings(creditBudget=int(value) if value else None)
                toggle.set_sensitive(bool(value))
                # A missing budget hides the meter without changing the user's visibility preference.
                toggle.handler_block(handler)
                try:
                    toggle.set_active(self.module_enabled("credits-percentage"))
                finally:
                    toggle.handler_unblock(handler)

        entry.connect("changed", changed)

    def build_module_preferences(self):
        listing = Gtk.ListBox(selection_mode=Gtk.SelectionMode.NONE)
        rows = {}
        for key, widget, purpose in self.ordered_modules():
            label = widget.name
            row = Gtk.ListBoxRow(activatable=False, selectable=False)
            rows[key] = row
            line = box(10, True)
            line.set_margin_top(8)
            line.set_margin_bottom(8)
            grip = Gtk.Label(label="⠿", valign=Gtk.Align.CENTER)
            grip.add_css_class("heading")
            grip.set_tooltip_text("Drag to move " + label)
            grip.set_cursor_from_name("grab")
            source = Gtk.DragSource(actions=Gdk.DragAction.MOVE)
            source.connect("prepare", lambda _, x, y, field=key: Gdk.ContentProvider.new_for_value(field))
            grip.add_controller(source)
            line.append(grip)
            fields = box(3)
            fields.set_hexpand(True)
            toggle = Gtk.Switch(active=self.module_enabled(key), valign=Gtk.Align.CENTER)
            toggle.update_property([Gtk.AccessibleProperty.LABEL], [label])
            handler = toggle.connect("notify::active", lambda item, _, field=key: self.set_module_enabled(field, item.get_active()))
            fields.append(text(label))
            fields.append(text(purpose, "dim"))
            if key == "credits-percentage":
                self.add_credit_budget(fields, toggle, handler)
            line.append(fields)
            line.append(toggle)
            row.set_child(line)
            drop = Gtk.DropTarget.new(str, Gdk.DragAction.MOVE)
            drop.connect("drop", lambda _, source_key, x, y, target=key: move(source_key, target, y))
            row.add_controller(drop)
            listing.append(row)

        def move(source, target, y):
            if source == target or source not in rows:
                return False
            row, destination = rows[source], rows[target]
            index = destination.get_index() + (y >= destination.get_height() / 2)
            if row.get_index() < index:
                index -= 1
            listing.remove(row)
            listing.insert(row, index)
            order = sorted(rows, key=lambda key: rows[key].get_index())
            self.update_settings(fieldOrder=order)
            return True

        def sync_field_list(order):
            for index, key in enumerate(order):
                row = rows[key]
                if row.get_index() != index:
                    listing.remove(row)
                    listing.insert(row, index)

        self.sync_field_list = sync_field_list
        return listing

    def hide_settings(self, *_):
        if self.settings_window is not None:
            self.settings_window.close()

    def show_settings(self, *_):
        if self.closed or self.exit_pending:
            return
        if self.settings_window is not None:
            self.settings_window.present()
            return
        if not self.get_visible():
            self.present()
        if not self.settings_ready:
            self.update_menu_status("Settings are not available yet; retry after the account reader starts.", warning=True)
            self.refresh()
            return
        group = Adw.PreferencesGroup()
        open_section = None

        def section(title, subtitle, icon):
            expander = Adw.ExpanderRow(title=title, subtitle=subtitle, use_markup=False)
            expander.add_prefix(Gtk.Image(icon_name=icon))
            group.add(expander)
            def on_expanded(row, _):
                nonlocal open_section
                if row.get_expanded():
                    # Start both native revealers in the same frame. Ignore the previous
                    # section's collapse notification if another header is already active.
                    previous, open_section = open_section, row
                    if previous is not None and previous is not row:
                        previous.set_expanded(False)
                elif open_section is row:
                    open_section = None

            expander.connect("notify::expanded", on_expanded)
            return expander

        appearance = section("Appearance", "Label position and font, size and opacity", "preferences-desktop-appearance-symbolic")
        fields = section("Widget fields", "Choose which fields to show and drag to reorder", "view-list-symbolic")
        alerts = section("Alerts", "Quota and credit thresholds", "preferences-system-notifications-symbolic")
        connection = section("Codex connection", "Executable and time zone", "network-server-symbolic")
        desktop = section("Desktop", "Taskbar visibility and startup", "preferences-system-symbolic")

        def switch(parent, title, key, default=False):
            row = Adw.SwitchRow(title=title, active=self.settings.get(key, default))
            row.connect("notify::active", lambda item, _: self.update_settings(**{key: item.get_active()}))
            parent.add_row(row)
            return row

        def choice(parent, title, labels, values, key, default):
            row = Adw.ComboRow(title=title, model=Gtk.StringList.new(labels))
            current = self.settings.get(key, default)
            row.set_selected(values.index(current) if current in values else values.index(default))
            row.connect("notify::selected", lambda item, _: self.update_settings(**{key: values[item.get_selected()]}))
            parent.add_row(row)

        def entry_row(parent, title, value, subtitle="", placeholder=None):
            row = Adw.ActionRow(title=title, subtitle=subtitle, use_markup=False)
            entry = Gtk.Entry(text=value, placeholder_text=placeholder, valign=Gtk.Align.CENTER,
                              width_chars=14)
            entry.update_property([Gtk.AccessibleProperty.LABEL], [title])
            row.add_suffix(entry)
            row.set_activatable_widget(entry)
            parent.add_row(row)
            return row, entry

        choice(appearance, "Field labels", ["Above values", "Below values", "Hidden"],
               ("above", "below", "hidden"), "labelPosition", "above")
        appearance.add_row(self.label_font_row())
        switch(appearance, f"Larger widget (+{LARGER_WIDGET_PERCENT}%)", "bigSize")
        choice(appearance, "Window opacity", ["25%", "50%", "75%", "100%"],
               (25, 50, 75, 100), "windowOpacityPercent", 100)

        field_list = box(8)
        for set_margin in (field_list.set_margin_start, field_list.set_margin_end,
                           field_list.set_margin_top, field_list.set_margin_bottom):
            set_margin(12)
        field_list.append(self.build_module_preferences())
        fields.add_row(Gtk.ListBoxRow(child=field_list, activatable=False, selectable=False))

        for threshold in (50, 20, 5):
            switch(alerts, f"{threshold}% remaining", f"alert{threshold}")
        switch(alerts, "Play a sound for alerts", "alertSound", True)
        existing = self.settings.get("creditsAlertThreshold")
        credit_hint = "Alert me when my balance falls to this amount or less. Leave blank to turn off."

        credit_row, credits = entry_row(alerts, "Credit alert threshold", "" if existing is None else str(existing),
                                       credit_hint, "Example: 1000")

        def credit_changed(*_):
            value = credits.get_text().strip()
            valid = not value or (value.isascii() and value.isdecimal() and len(value) <= 10 and int(value) <= 2_147_483_647)
            credit_row.set_subtitle(credit_hint if valid else "Enter a whole number from 0 to 2147483647.")
            if valid:
                self.update_settings(creditsAlertThreshold=int(value) if value else None)

        credits.connect("changed", credit_changed)
        path_hint = "Uses your existing Codex ChatGPT sign-in."
        executable_row, executable = entry_row(connection, "Codex executable", self.settings.get("codexPath", "codex"), path_hint)
        zones = sorted(available_timezones())
        current = self.settings.get("timeZoneId", "UTC")
        if current not in zones:
            zones.insert(0, current)
        timezone = Adw.ComboRow(title="Time zone", model=Gtk.StringList.new(zones),
                                selected=zones.index(current), enable_search=True)
        connection.add_row(timezone)

        def executable_changed(*_):
            path = executable.get_text().strip()
            executable_row.set_subtitle(path_hint if path else "Choose a Codex executable.")
            if path:
                self.update_settings(codexPath=path)

        def timezone_changed(*_):
            selected = timezone.get_selected()
            if selected < len(zones):
                self.update_settings(timeZoneId=zones[selected])

        executable.connect("changed", executable_changed)
        timezone.connect("notify::selected", timezone_changed)
        taskbar = switch(desktop, "Show in taskbar", "showInTaskbar", True)
        if self.x11_surface() is None:
            taskbar.set_sensitive(False)
            taskbar.set_subtitle("The Wayland compositor controls taskbar visibility.")
        self.add_startup_preference(desktop)

        for setter in (group.set_margin_start, group.set_margin_end, group.set_margin_top, group.set_margin_bottom):
            setter(16)
        scroll = Gtk.ScrolledWindow(child=group, hscrollbar_policy=Gtk.PolicyType.NEVER, vexpand=True)
        monitor = self.get_display().get_monitor_at_surface(self.get_surface()) if self.get_surface() else None
        geometry = monitor.get_geometry() if monitor else None
        width = min(660, int(geometry.width * .94)) if geometry else 660
        height = min(800, int(geometry.height * .94)) if geometry else 800
        window = Gtk.Window(application=self.get_application(), transient_for=self, destroy_with_parent=True,
                            modal=False, resizable=True, title="OpenAI Usage · Settings",
                            default_width=width, default_height=height)
        window.set_size_request(min(width, 480), min(height, 320))
        window.connect("map", self.sync_dialog_pin)
        header = Gtk.HeaderBar(show_title_buttons=True)
        done = Gtk.Button(label="Done")
        done.connect("clicked", self.hide_settings)
        header.pack_end(done)
        window.set_titlebar(header)
        surface = box(0)
        surface.append(scroll)
        self.settings_status_label = text("", "warning")
        self.settings_status_label.set_margin_start(16)
        self.settings_status_label.set_margin_end(16)
        self.settings_status_label.set_margin_bottom(16)
        self.set_settings_error(self.settings_error)
        surface.append(self.settings_status_label)
        window.set_child(surface)

        def on_close(dialog):
            if self.settings_window is dialog:
                self.settings_window = self.settings_status_label = None
                self.sync_field_list = None
                self.save_async()
            return False

        def key_pressed(_, key, *_args):
            if key != Gdk.KEY_Escape:
                return False
            self.hide_settings()
            return True

        keys = Gtk.EventControllerKey()
        keys.connect("key-pressed", key_pressed)
        window.add_controller(keys)
        window.connect("close-request", on_close)
        self.settings_window = window
        window.present()
