"""Native linear workflow editor and detachable timer for the GTK control desk."""

from copy import deepcopy
from threading import Event
from time import monotonic

import gi

from studio_bridge import StudioPlayback, WorkflowTransitionRecoveryError
from diagnostics import get_logger
from panel_theme import SCENE_COLORS
from presenter_timer import PresenterTimer
from workflow_dialogs import LibraryDialog, step_dialog, workflow_details
from workflow_widgets import (
    TRANSITIONS,
    add,
    box,
    button,
    icon,
    icon_button,
    text,
    timecode,
    tool_button,
)
from workflows import new_step

gi.require_version("Gtk", "4.0")
from gi.repository import Gdk, GLib, Gtk  # noqa: E402

logger = get_logger(__name__)


class WorkflowPanel:
    def __init__(self, panel, library, scenes):
        self.panel = panel
        self.library = library
        self.scenes = {name: (icon, title) for name, icon, title, _ in scenes}
        self.player = StudioPlayback(panel.obs)
        self.current = 0
        self.selected = None
        self.manager = None
        self.checking = False
        self.take_hold_ticket = None
        self.take_command = None
        self.ticker = None
        self.cancel = Event()
        self.session = None
        self.dispatched = None
        self.confirmed_scene = None
        self.recording_seen = False
        self.timer_window = None
        self.record_cue = None
        self.control_rows = []
        self.build()
        self.refresh()

    @property
    def timer_options(self):
        return self.panel.preferences["timer"]

    @property
    def flow(self):
        return self.library.project["workflows"][self.current]

    def build(self):
        self.page = box(True, 14)
        self.panel.add_tab(self.panel.tabs, self.page, "Workflow")
        self.editor = box(True, 0)
        self.workflow_name = text(style="workflow-title", truncate=True)
        self.project_name = text(style="dim-label", truncate=True)
        for label in (self.project_name, self.workflow_name):
            label.skip_localization = True
        names = add(box(True, 2), self.project_name, self.workflow_name)
        names.set_hexpand(True)
        self.library_button = tool_button("folder-open-symbolic", "Library", self.open_library)
        self.library_button.set_valign(Gtk.Align.CENTER)
        self.page.append(add(self.editor, add(box(), names, self.library_button)))

        board = box(True, 0)
        board.add_css_class("workflow-board")
        heading = text("Sequence", "heading")
        heading.set_hexpand(True)
        self.total = text(style="workflow-metric")
        self.target_display = text(style="dim-label")
        self.target_button = icon_button(
            "document-edit-symbolic", self.tr("Edit workflow"), self.edit_workflow
        )
        self.target_button.add_css_class("workflow-small")
        head = add(box(spacing=10), heading, self.total, self.target_display, self.target_button)
        head.add_css_class("workflow-board-header")
        self.strip = Gtk.ScrolledWindow(hexpand=True)
        self.strip.set_policy(Gtk.PolicyType.AUTOMATIC, Gtk.PolicyType.NEVER)
        self.strip.set_overlay_scrolling(False)
        self.strip.set_size_request(-1, 174)
        self.timeline = box(spacing=3)
        self.timeline.set_hexpand(True)
        self.timeline.set_margin_start(12)
        self.timeline.set_margin_end(12)
        self.timeline.skip_localization = True
        self.strip.set_child(self.timeline)
        self.drop_on(self.timeline, None)

        self.rehearse = tool_button(
            "media-playback-start-symbolic", "Rehearse", lambda: self.start(False)
        )
        self.live = button("Play in OBS", lambda: self.start(True))
        self.live.add_css_class("suggested-action")
        self.launch_actions = add(box(), self.rehearse, self.live)
        self.transport = self.controls()
        spacer = box()
        spacer.set_hexpand(True)
        self.timer_button = tool_button(
            "preferences-system-time-symbolic", "Open timer", self.open_timer
        )
        footer = add(box(), self.launch_actions, self.transport, spacer, self.timer_button)
        footer.add_css_class("workflow-board-footer")
        add(board, head, self.strip, footer)
        self.page.append(board)

        self.status = Gtk.Label(xalign=0, wrap=True)
        self.status.add_css_class("dim-label")
        self.notice = Gtk.Label(xalign=0, wrap=True, visible=False)
        self.notice.connect(
            "notify::label", lambda note, _: note.set_visible(bool(note.get_label()))
        )
        add(self.page, self.status, self.notice)
        self.options = Gtk.Expander(label="Scene palette", expanded=True)
        self.options.add_css_class("workflow-palette")
        grid = Gtk.FlowBox(selection_mode=Gtk.SelectionMode.NONE, homogeneous=True,
                           min_children_per_line=1, max_children_per_line=2,
                           row_spacing=6, column_spacing=8, margin_top=10)
        for name, (_, title) in self.scenes.items():
            item = Gtk.Button()
            item.add_css_class("workflow-source")
            image = self.scene_icon(name, 17)
            item.set_child(add(box(spacing=9), image, text(title, truncate=True)))
            item.connect("clicked", lambda _, scene=name: self.insert_scene(scene))
            self.drag_from(item, "scene:" + name, Gdk.DragAction.COPY)
            grid.append(item)
        self.options.set_child(grid)
        self.page.append(self.options)

    @property
    def tr(self):
        return self.panel.localizer.text

    def open_library(self):
        if self.active:
            return None
        if self.manager is None:
            self.manager = LibraryDialog(self)
        self.manager.present()
        return self.manager

    def edit_workflow(self):
        if self.active:
            return None
        return workflow_details(self, self.panel.window, self.flow["id"])

    def edit_step(self, identifier):
        if self.active or self.index_of(identifier) is None:
            return None
        self.choose_step(identifier)
        return step_dialog(self, identifier)

    def select_library_item(self, project_id, flow_id=None):
        if self.active:
            return
        if self.library.project["id"] != project_id:
            if self.panel.applying_titles:
                raise ValueError("Wait for project cards to finish.")
            self.library.select_project(project_id)
            self.current = 0
            self.panel.switch_card_project()
            self.notice.set_label("Apply the project to update the cards in OBS.")
        if flow_id is not None:
            self.current = next(
                n
                for n, item in enumerate(self.library.project["workflows"])
                if item["id"] == flow_id
            )
        self.selected = None
        self.refresh()

    def refresh(self):
        self.current = min(self.current, len(self.library.project["workflows"]) - 1)
        self.panel.obs.live("selectWorkflow", id=self.flow["id"])
        self.workflow_name.set_label(self.flow["name"])
        self.project_name.set_label(self.library.project["name"])
        self.project_name.set_tooltip_text(self.library.project["name"])
        self.workflow_name.set_tooltip_text(self.flow["name"])
        self.panel.update_workflow_context(self.library.project["name"], self.flow["name"])
        self.render_steps()
        self.display()

    def scene_icon(self, name, size):
        image = icon(self.scenes[name][0], size)
        image.add_css_class("workflow-scene-icon")
        image.add_css_class("scene-" + SCENE_COLORS[name][0])
        return image

    def render_steps(self):
        while child := self.timeline.get_first_child():
            self.timeline.remove(child)
        self.step_widgets = {}
        self.highlighted = None
        self.track_locked = None
        steps = self.flow["steps"]
        self.timeline.set_spacing(3 if steps else 0)
        if not steps:
            empty = box(True, 7)
            empty.set_halign(Gtk.Align.CENTER)
            empty.set_valign(Gtk.Align.CENTER)
            empty.set_hexpand(True)
            empty_icon = icon("list-add-symbolic", 24)
            empty_icon.add_css_class("dim-label")
            hint = Gtk.Label(label=self.tr("Drag scenes here or choose a scene below."), wrap=True)
            add(empty, empty_icon, hint)
            self.timeline.append(empty)
        elapsed = 0
        for index, step in enumerate(steps):
            if index:
                arrow = icon("go-next-symbolic", 15)
                arrow.add_css_class("dim-label")
                self.timeline.append(arrow)
            card = self.step_card(index, step, elapsed)
            self.timeline.append(card)
            self.step_widgets[step["id"]] = card
            elapsed += step["seconds"]
        self.choose_step(self.selected)
        self.total.set_label(f"{self.tr('Total')}  {timecode(elapsed)}")
        target = self.flow["targetSeconds"]
        self.target_display.set_visible(target is not None)
        if target is not None:
            self.target_display.set_label(f"{self.tr('Target')}  {timecode(target)}")
            self.target_display.set_tooltip_text(
                f"{timecode(abs(elapsed - target))} "
                + self.tr("over target" if elapsed > target else "under target")
                if elapsed != target
                else None
            )
            if elapsed > target:
                self.target_display.add_css_class("workflow-over")
            else:
                self.target_display.remove_css_class("workflow-over")

    def step_card(self, index, step, elapsed):
        name = step["scene"]
        title = self.scene_title(name)
        identifier = step["id"]
        card = Gtk.Button(valign=Gtk.Align.CENTER)
        card.set_hexpand(False)
        card.add_css_class("workflow-step")
        card.set_size_request(154, -1)
        color_name = SCENE_COLORS[name][0]
        card.add_css_class("step-" + color_name)
        number = text(f"{index + 1:02d}", "workflow-position")
        number.set_hexpand(True)
        edit = icon("document-edit-symbolic", 13)
        edit.add_css_class("workflow-step-edit")
        top = add(box(), number, edit, self.scene_icon(name, 23))
        name_label = text(title, "workflow-step-name", truncate=True)
        name_label.set_max_width_chars(16)
        duration = text(timecode(step["seconds"]), "workflow-step-time")
        meta = text(f"{self.tr('Starts at')} {timecode(elapsed)}", "workflow-secondary")
        content = add(box(True, 4), top, name_label, duration, meta)
        transition = step.get("transition", "default")
        if transition != "default":
            meta.set_label(f"{timecode(elapsed)}   ·   {self.tr(TRANSITIONS[transition])}")
        card.set_child(content)
        card.set_tooltip_text(f"{self.tr('Edit step')} · {title}")
        card.update_property(
            [Gtk.AccessibleProperty.LABEL],
            [
                f"{index + 1}. {title}, {self.tr('Starts at')} {timecode(elapsed)}, {timecode(step['seconds'])}"
            ],
        )
        card.connect("clicked", lambda _: self.edit_step(identifier))
        self.drag_from(card, "step:" + identifier, Gdk.DragAction.MOVE)
        self.drop_on(card, identifier)
        return card

    def scene_title(self, name):
        return self.tr(self.scenes.get(name, (None, name))[1])

    def index_of(self, key):
        return next((i for i, s in enumerate(self.flow["steps"]) if s["id"] == key), None)

    def choose_step(self, key):
        self.selected = key if key in self.step_widgets else None
        for identifier, widget in self.step_widgets.items():
            if identifier == self.selected:
                widget.add_css_class("workflow-selected")
            else:
                widget.remove_css_class("workflow-selected")

    def focus_step(self, identifier):
        if identifier in self.step_widgets:
            self.step_widgets[identifier].grab_focus()

    def reveal_step(self, identifier):
        card = self.step_widgets.get(identifier)
        if card is None:
            return

        def after_layout(widget, _clock):
            if (
                self.step_widgets.get(identifier) is not widget
                or (self.highlighted or self.selected) != identifier
            ):
                return GLib.SOURCE_REMOVE
            if widget.get_width() == 0:
                return GLib.SOURCE_CONTINUE
            ok, bounds = widget.compute_bounds(self.timeline)
            if ok:
                margin = self.timeline.get_margin_start()
                left = bounds.get_x() + margin
                # Include the two-pixel focus ring and the track's side inset.
                padding = margin + 2
                self.strip.get_hadjustment().clamp_page(
                    left - padding, left + bounds.get_width() + padding
                )
            return GLib.SOURCE_REMOVE

        card.add_tick_callback(after_layout)

    def persist(self):
        started = monotonic()
        try:
            self.library.save()
            self.notice.set_label("")
            saved = True
        except (ValueError, OSError) as error:
            logger.exception("Workflow edit could not be saved", extra={"operation": "workflow.edit.failed"})
            self.notice.set_label(str(error))
            saved = False
        self.refresh()
        if saved:
            self.reveal_step(self.selected)
            logger.info("Workflow edit saved", extra={
                "operation": "workflow.edit.saved",
                "elapsed_ms": (monotonic() - started) * 1000,
            })
        return saved

    def insert_scene(self, name, index=None):
        if self.active:
            return
        steps = self.flow["steps"]
        step = new_step(name)
        steps.insert(len(steps) if index is None else index, step)
        self.selected = step["id"]
        self.persist()

    def drag_from(self, widget, payload, action):
        source = Gtk.DragSource(actions=action)
        source.connect(
            "prepare",
            lambda *_: None if self.active else Gdk.ContentProvider.new_for_value(payload),
        )
        widget.add_controller(source)

    def drop_on(self, widget, target_key):
        target = Gtk.DropTarget.new(str, Gdk.DragAction.COPY | Gdk.DragAction.MOVE)

        def drop(_, payload, x, _y):
            if self.active:
                return False
            steps = self.flow["steps"]
            index = len(steps) if target_key is None else self.index_of(target_key)
            if index is None:
                return False
            if target_key is not None and x >= widget.get_width() / 2:
                index += 1
            kind, _, key = payload.partition(":")
            if kind == "scene" and key in self.scenes:
                self.insert_scene(key, index)
            elif kind == "step" and (source := self.index_of(key)) is not None:
                steps.insert(index - (source < index), steps.pop(source))
                self.selected = key
                self.persist()
            else:
                return False
            return True

        target.connect("drop", drop)
        widget.add_controller(target)

    def controls(self):
        pause = button("Pause", self.toggle_pause)
        advance = button("Next", self.next_step)
        stop = button("Stop", self.stop)
        self.control_rows.append((pause, advance, stop))
        return add(box(), pause, advance, stop)

    def open_timer(self):
        if self.timer_window is None:
            self.timer_window = PresenterTimer(self)
        self.timer_window.present()
        self.display()
        return self.timer_window

    def apply_timer_options(self, options):
        self.panel.preferences = self.panel.obs.live("saveTimer", timer=options)
        if self.timer_window is not None:
            self.timer_window.configure()
        self.display()

    def show_record_cue(self, color, seconds):
        first = self.record_cue is None
        self.record_cue = color, seconds
        if first:
            self.open_timer()
        else:
            self.display()

    def clear_record_cue(self):
        self.record_cue = None
        self.display()

    @property
    def active(self):
        return self.checking or self.player.state in ("switching", "running", "paused")

    def start_free(self):
        if self.active:
            return
        self.panel.cancel_record_cue()
        self.player.start_timer(self.timer_options["freeSeconds"])
        self.schedule()

    def check(self):
        """Check the selected workflow without sending a scene or recording command."""
        if self.active or not self.flow["steps"] or not self.panel.obs_connected:
            return
        self.checking = True
        self.cancel = cancel = Event()
        steps = deepcopy(self.flow["steps"])
        self.display()

        def finished(_value, error, _operation):
            if cancel.is_set():
                return
            self.checking = False
            message = str(error) if error else self.tr("Workflow ready")
            self.panel.live_desk.preflight.set_label(message)
            if error:
                index = getattr(error, "step_index", None)
                if isinstance(index, int) and 0 <= index < len(steps):
                    # GtkNotebook can wrap pages in an internal GtkStack.
                    for position in range(self.panel.tabs.get_n_pages()):
                        child = self.panel.tabs.get_nth_page(position)
                        if self.page.is_ancestor(child):
                            self.panel.tabs.set_current_page(position)
                            break
                    self.choose_step(steps[index]["id"])
                    self.reveal_step(steps[index]["id"])
                self.notice.set_label(message)
            self.display()

        self.panel.submit_task(self.panel.obs.workflow_preflight,
            ([step["scene"] for step in steps], [step.get("transition", "default") for step in steps]),
            finished, operation="workflow_check")

    def start(self, live):
        if self.active or not self.flow["steps"]:
            return
        self.panel.cancel_record_cue()
        steps = deepcopy(self.flow["steps"])
        self.cancel = Event()
        self.dispatched = None
        if live:
            if self.panel.applying_titles:
                self.notice.set_label("Wait for project cards to finish.")
                return
            if not self.panel.obs_connected:
                self.notice.set_label("Connect to OBS before playing the workflow.")
                return
            self.checking = True
            self.recording_seen = False
            cancel = self.cancel

            def ready(result, error, _):
                if cancel.is_set():
                    return
                self.checking = False
                if error:
                    self.stop(str(error))
                    return
                socket, collection, self.confirmed_scene, recording = result
                self.recording_seen |= recording
                self.session = socket, collection
                self.player.start(steps, live=True)
                self.schedule()

            self.panel.submit_task(
                self.panel.obs.workflow_preflight,
                ([s["scene"] for s in steps], [s.get("transition", "default") for s in steps]),
                ready,
                operation="workflow_preflight",
            )
        else:
            self.player.start(steps)
            self.schedule()
        self.open_timer()

    def schedule(self):
        self.dispatch_pending()
        self.display()
        if self.ticker is None and self.player.state == "running":
            self.ticker = GLib.timeout_add(200, self.tick)

    def dispatch_pending(self):
        if not self.player.pending:
            return
        token, scene = self.player.pending
        if token == self.dispatched:
            return
        self.dispatched = token
        cancel = self.cancel

        def complete(result, error, _):
            if cancel.is_set() or not self.player.is_pending(token):
                if isinstance(error, WorkflowTransitionRecoveryError):
                    self.notice.set_label(str(error))
                return
            if error or result is None:
                self.stop(str(error) if error else "Workflow stopped.")
                return
            self.confirmed_scene, recording = result
            self.recording_seen |= recording
            self.player.confirm(token, self.confirmed_scene)
            self.schedule()

        self.panel.submit_task(
            self.panel.obs.workflow_switch,
            (
                self.session,
                self.confirmed_scene,
                scene,
                cancel,
                self.recording_seen,
                self.player.steps[self.player.index].get("transition", "default"),
            ),
            complete,
            operation="workflow_switch",
        )

    def observe(self, result, error=None):
        if (self.player.mode == "live" and self.active) or self.checking:
            if (
                error
                or not result.get("connectionAvailable", True)
                or not result.get("statusFresh", True)
                or type(result.get("outputActive")) is not bool
                or type(result.get("outputPaused")) is not bool
            ):
                self.stop("OBS status is unconfirmed.")
            elif ((result["outputPaused"] and self.take_hold_ticket != self.player.ticket)
                  or (self.take_hold_ticket == self.player.ticket and not result["outputPaused"] and not self.take_command)
                  or (self.recording_seen and not result["outputActive"])):
                self.stop("Recording was paused or stopped.")
            else:
                self.recording_seen |= result["outputActive"]
                if self.player.state in ("running", "paused"):
                    self.player.observe(result["currentProgramSceneName"])
                    if self.player.state == "stopped":
                        self.cancel.set()
        self.display()

    def manual_override(self):
        if self.checking or (self.player.mode == "live" and self.active):
            self.stop("Manual control.")

    @property
    def can_toggle_take_pause(self):
        if self.checking or self.take_command or self.player.state not in ("paused", "running"):
            return False
        return (self.player.mode != "live" or
                (self.panel.obs_connected and (not self.panel.recording or self.panel.commands.get("canPause", False))))

    def recording_pause(self, hold):
        if not self.can_toggle_take_pause or (not hold and self.take_hold_ticket != self.player.ticket):
            return
        scene = self.confirmed_scene
        if not scene:
            return
        command = (self.player.ticket, hold)
        if hold:
            self.player.pause()
            self.take_hold_ticket = self.player.ticket
        self.take_command = command
        if not self.panel.perform(self.panel.obs.take_pause, hold, scene, self.cancel, operation="take_pause"):
            self.stop("Recording state changed. Check OBS.")
        self.display()

    def settle_take(self, result):
        command = self.take_command
        self.take_command = None
        if not command or self.player.ticket != command[0]:
            return
        hold = command[1]
        if (not result.get("statusFresh") or not result.get("connectionAvailable") or not result.get("outputActive")
                or result.get("outputPaused") != hold or result.get("currentProgramSceneName") != self.confirmed_scene):
            self.stop("Recording state changed. Check OBS.")
        elif not hold:
            self.take_hold_ticket = None
            self.player.resume()
            self.schedule()
        self.display()

    def toggle_pause(self):
        if not self.can_toggle_take_pause:
            return
        if self.player.mode == "live" and self.panel.recording:
            self.panel.manual_pause()
            return
        if self.player.state == "running":
            self.player.pause()
        elif self.player.state == "paused":
            self.player.resume()
            self.schedule()
        self.display()

    def next_step(self):
        self.player.next()
        self.dispatch_pending()
        self.display()

    def stop(self, reason=""):
        self.panel.cancel_record_cue()
        self.cancel.set()
        self.checking = False
        self.take_hold_ticket = self.take_command = None
        self.player.stop(reason)
        self.display()

    def tick(self):
        self.player.tick()
        self.dispatch_pending()
        self.display()
        if self.player.state != "running":
            self.ticker = None
            return GLib.SOURCE_REMOVE
        return GLib.SOURCE_CONTINUE

    def display_track(self, active):
        if self.track_locked != active:
            self.track_locked = active
            if active:
                self.timeline.add_css_class("workflow-playing")
            else:
                self.timeline.remove_css_class("workflow-playing")
            for card in self.step_widgets.values():
                card.set_focusable(not active)
        identifier = None
        if active and not self.checking and self.player.steps:
            identifier = self.player.steps[self.player.index]["id"]
        if identifier == self.highlighted:
            return
        if previous := self.step_widgets.get(self.highlighted):
            previous.remove_css_class("workflow-now")
        self.highlighted = identifier
        if card := self.step_widgets.get(identifier):
            card.add_css_class("workflow-now")
            self.reveal_step(identifier)

    def display(self):
        player = self.player
        active = self.active
        tr = self.panel.localizer.text
        self.editor.set_sensitive(not active)
        self.target_button.set_sensitive(not active)
        self.display_track(active)
        self.transport.set_visible(active)
        self.launch_actions.set_visible(not active)
        self.status.set_visible(active or bool(player.reason) or player.state == "finished")
        self.options.set_sensitive(not active)
        self.rehearse.set_sensitive(not active and bool(self.flow["steps"]))
        self.live.set_sensitive(
            not active
            and not self.panel.applying_titles
            and self.panel.obs_connected
            and bool(self.flow["steps"])
        )
        for pause, advance, stop in self.control_rows:
            label = "Resume" if player.state == "paused" else "Pause"
            if player.mode == "live" and self.panel.recording:
                label = "Resume recording and workflow" if player.state == "paused" else "Pause recording and workflow"
            pause.set_label(tr(label))
            pause.set_sensitive(self.can_toggle_take_pause)
            advance.set_sensitive(
                not self.checking and player.mode != "timer" and player.state == "running"
            )
            stop.set_sensitive(active)
        state = {
            "idle": "Ready",
            "switching": "Changing scene…",
            "running": "Running",
            "paused": "Paused",
            "finished": "Finished",
            "stopped": "Stopped",
        }[player.state]
        title = tr("Checking OBS…" if self.checking else state)
        if not self.checking and player.mode == "timer":
            title += " · " + tr("Free timer")
        elif not self.checking and player.steps and 0 <= player.index < len(player.steps):
            mode = "OBS" if player.mode == "live" else tr("Rehearsal")
            title = (
                mode + " · " + title + " · " + self.scene_title(player.steps[player.index]["scene"])
            )
        if player.reason and not self.checking:
            title += " · " + tr(player.reason)
        self.status.set_label(
            title + (" · " + timecode(player.remaining) if active and not self.checking else "")
        )
        if self.panel.live_desk is not None:
            self.panel.live_desk.render()
        if self.timer_window is not None and self.timer_window.get_visible():
            self.timer_window.update_display("Checking OBS…" if self.checking else state)

    def close(self):
        self.cancel.set()
        if self.ticker is not None:
            GLib.source_remove(self.ticker)
            self.ticker = None
        if self.timer_window is not None:
            self.timer_window.destroy()

class LiveDesk:
    """Render native live controls. Scene identifiers sent to OBS stay untranslated."""

    def __init__(self, panel):
        self.panel = panel
        page = box(True, 12)
        panel.add_tab(panel.tabs, page, "Live desk", position=0)
        self.air = self.metric(page, "On air")
        self.up_next = self.metric(page, "Next scene")
        self.clock = self.metric(page, "Scene remaining")
        self.forecast = text()
        page.append(self.forecast)
        self.recording = text(style="heading")
        self.microphone = text(style="heading")
        self.mic_signal = text()
        self.outcome = text()
        self.outcome.set_wrap(True)
        self.preflight = text()
        self.preflight.set_wrap(True)
        self.advance = button("Next", lambda: panel.workflow.next_step())
        self.pause = button("Pause", panel.manual_pause)
        self.hide = button("Privacy: video and audio", panel.toggle_privacy)
        self.stop = button("Stop and save", panel.request_stop)
        self.mark = button("Mark for retake", panel.mark_retake)
        self.mark.set_tooltip_text(panel.localizer.text("Save a marker at the current recording time. Keep speaking and review it after the take."))
        self.marker_note = Gtk.Label(xalign=0, wrap=True, selectable=True, visible=False)
        self.check = button("Check workflow", lambda: panel.workflow.check())
        actions = Gtk.FlowBox(selection_mode=Gtk.SelectionMode.NONE, homogeneous=True,
                              row_spacing=8, column_spacing=8, min_children_per_line=1)
        for item in (self.advance, self.pause, self.hide, self.stop, self.mark):
            actions.insert(item, -1)
        self.page = page
        page.append(self.marker_note)
        add(page, self.recording, self.microphone, self.mic_signal, actions, self.outcome, self.check, self.preflight)
        self.render()

    @staticmethod
    def metric(parent, label):
        value = text(style="title-2")
        value.set_wrap(True)
        add(parent, text(label, "dim-label"), value)
        return value

    def show_marker(self, path, timecode=""):
        label = self.panel.localizer.text("Retake markers")
        self.marker_note.set_label(" · ".join(part for part in [label, timecode, path] if part))
        self.marker_note.set_visible(True)

    def add_deck(self, deck):
        self.deck_option = Gtk.CheckButton(label="Use D200H as a secondary monitor")
        self.deck_option.set_active(deck.enabled)
        self.deck_option.connect("toggled", lambda button: deck.set_enabled(button.get_active()))
        self.page.append(self.deck_option)

    def render(self):
        panel = self.panel
        self.mark.set_sensitive(panel.can_mark_retake)
        flow = panel.workflow
        player = flow.player if flow else None
        commands = panel.commands
        ready = commands.get("canCommand", False) and not panel.stop_in_flight
        tr = panel.localizer.text
        snapshot = panel.obs.cached_snapshot or panel.live_snapshot
        current = snapshot.get("onAirScene") if panel.obs_connected else None
        self.air.set_label(flow.scene_title(current) if flow and current else tr(current or "Unknown"))
        next_step = snapshot.get("nextStep")
        if flow and not flow.active:
            next_step = next(iter(flow.flow["steps"]), None)
        self.up_next.set_label(flow.scene_title(next_step["scene"]) if flow and next_step else "—")
        self.clock.set_label(timecode(snapshot["remainingSeconds"]) if flow and flow.active else "—")
        self.recording.set_label(panel.obs_status.get_label())
        mic = snapshot.get("microphoneMessage") if panel.obs_connected else None
        self.microphone.set_label(tr(mic) if mic else tr("Microphone") + " · " + tr("Unknown"))
        status = snapshot.get("status") or {}
        level = status.get("microphoneLevel")
        if flow and flow.active and player.state == "running":
            level = player.microphone_level
        signal = {"low": "Microphone level low", "clip": "Microphone clipping",
                  "ok": "Microphone level OK", "unknown": "Microphone level unavailable"}.get(level)
        self.mic_signal.set_visible(bool(signal and panel.obs_connected and status.get("isFresh") and
                                         status.get("isRecording") and not status.get("isPaused")))
        self.mic_signal.set_label(tr(signal) if signal else "")
        for css, state in (("error", "clip"), ("warning", "low")):
            if level == state:
                self.mic_signal.add_css_class(css)
            else:
                self.mic_signal.remove_css_class(css)
        offset = (player.five_minute_offset if player and player.state == "running"
                  else snapshot.get("fiveMinuteOffsetSeconds"))
        self.forecast.set_visible(bool(flow and flow.active and offset is not None))
        if offset is not None:
            sign = "-" if offset < 0 else "+"
            self.forecast.set_label(f"{tr('Forecast vs 5:00')}  {sign}{timecode(abs(offset))}")
        self.advance.set_sensitive(bool(ready and flow and not flow.checking and player.mode != "timer"
                                        and player.state == "running"))
        self.pause.set_label(tr(panel.recording_pause_label))
        self.pause.set_sensitive(panel.can_pause_recording)
        self.hide.set_label(tr("Restore scene and audio" if panel.privacy_active else "Privacy: video and audio"))
        self.hide.set_tooltip_text(tr("Switch to the privacy scene and mute the microphone and desktop audio. Press again to restore the previous scene and audio."))
        self.hide.set_sensitive(panel.can_toggle_privacy)
        self.stop.set_sensitive(commands.get("canStop", False) and not panel.stop_in_flight)
        self.check.set_sensitive(bool(ready and flow and not flow.active and flow.flow["steps"]))
        self.outcome.set_label(panel.stop_display_text())
