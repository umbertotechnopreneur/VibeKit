// SPDX-License-Identifier: GPL-3.0-or-later
import Clutter from 'gi://Clutter';
import GLib from 'gi://GLib';
import {acquireShellEffects} from './shared/shell-effects.js';
import {registerEffectStop} from './shared/effect-stop.js';
import Meta from 'gi://Meta';
import Shell from 'gi://Shell';
import St from 'gi://St';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import {betaUpdateMessage, watchBeta} from './shared/beta-expiry.js';
import {Extension} from 'resource:///org/gnome/shell/extensions/extension.js';
import {RippleEffect} from './effect.js';
import {RecoveryPolicy, readResourceSample, retryDelay} from './recovery.js';
import {FramePacer} from './frame-pacing.js';
import {RipplePanelMenu} from './panel-menu.js';
import {scheduleStartupGpuJoke} from './gpu-joke-notifications.js';
import {clipRipplePatch, safePatchSize} from './patch-geometry.js';
import {MONITOR_SELECTION_KEY, selectMonitors} from './shared/monitor-selection.js';

const NUMBERS = ['strength', 'speed', 'wavelength', 'rings', 'lifetime',
    'damping', 'light', 'radius', 'aspect', 'chromatic-separation', 'chromatic-blend',
    'crest-intensity', 'ripples-intensity', 'liquid-intensity'];
const SWITCHES = ['invert', 'chromatic-enabled', 'crest-enabled', 'ripples-enabled', 'liquid-enabled'];
const START_DELAY_MS = 10_000;
const POINTER_POLL_MS = 8;
const now = () => GLib.get_monotonic_time() / 1e6;

export default class RippleExtension extends Extension {
    enable() {
        const notifyExpired = () => Main.notify(`${this.metadata.name} update required`, betaUpdateMessage);
        this._cancelBetaWatch = watchBeta(this.dir, () => {
            try { this.disable(); }
            finally { notifyExpired(); }
        });
        if (!this._cancelBetaWatch) {
            notifyExpired();
            return;
        }
        this._settings = this.getSettings();
        this._effects = acquireShellEffects(global.stage, Main.layoutManager, () => {
            this._clear();
            this._refreshMonitors();
        });
        this._memoryWatch = null;
        this._patches = [];
        this._monitors = [];
        this._signals = [];
        this._panicRegistered = false;
        this._settings.set_boolean('panic-available', false);
        this._frameSubscription = null;
        this._pacer = new FramePacer(this._settings.get_int('fps'));
        this._pointerTimer = 0;
        this._startTimer = 0;
        this._lastPressed = false;
        this._lastClick = 0;
        this._previousFrame = 0;
        this._lagCount = 0;
        this._diagnosticTimer = 0;
        this._diagnosticPrevious = null;
        this._recoveryTimer = 0;
        this._recovery = null;
        this._recoveryFailures = 0;
        this._lastAutoRestart = 0;
        // A new login/extension reload always starts with refraction off.
        this._settings.set_boolean('recovery-pending', false);
        this._settings.set_boolean('active', false);
        this._settings.set_string('status', 'Ready');
        this._panel = new RipplePanelMenu(this, this._settings, () => this._leaseValid(), () => {
            this._cancelRecovery();
            this._settings.set_boolean('active', false);
        });
        this._releaseStop = registerEffectStop(global.stage, () => this._panel._setAll(false));
        this._connect(this._settings, 'changed', (_settings, key) => {
            // Heartbeats change every second and must never produce log traffic.
            if (key !== 'lease-until')
                this._queueDiagnostic();
            if (key === 'active') {
                if (!this._settings.get_boolean('active')) {
                    this._cancelStart();
                    this._clear();
                    this._stopPointerPolling();
                    this._settings.set_string('status', 'Stopped');
                } else {
                    this._cancelRecovery();
                    this._startTimer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, START_DELAY_MS, () => {
                        this._startTimer = 0;
                        if (this._leaseValid())
                            this._refreshMonitors();
                        else
                            this._stop('Controller heartbeat expired or invalid');
                        return GLib.SOURCE_REMOVE;
                    });
                    this._settings.set_string('status', 'Starting…');
                }
            }
            else if (key === 'recovery-pending' && !this._settings.get_boolean('recovery-pending')) {
                this._cancelRecovery();
                if (!this._settings.get_boolean('active'))
                    this._settings.set_string('status', 'Stopped');
            }
            else if (key === 'auto-restart' && !this._settings.get_boolean('auto-restart'))
                this._cancelRecovery();
            else if (key === 'panic-enabled')
                this._syncPanic();
            else if (key === 'fps')
                this._pacer.setRate(this._settings.get_int('fps'));
            else if (key === MONITOR_SELECTION_KEY)
                this._refreshMonitors();
            else if (['target', 'patch-size'].includes(key))
                this._clear();
            else if (key === 'max-waves') {
                while (this._patches.length > this._settings.get_int('max-waves'))
                    this._removePatch(this._patches[0]);
            }
            else if (NUMBERS.includes(key) || SWITCHES.includes(key)) {
                const values = this._values();
                for (const patch of this._patches)
                    patch.effect.configure(values);
            }
            if (key === 'active' || key === 'status' || key === 'recovery-pending')
                this._panel?.update();
            else if (key === 'lease-until')
                this._panel?.updateLease();
        });
        this._connect(global.stage, 'captured-event', (stage, event) => {
            if (event.type() === Clutter.EventType.BUTTON_PRESS && event.get_button() === 1) {
                const [x, y] = event.get_coords();
                this._onClick(x, y, stage.get_event_actor(event));
            }
            return Clutter.EVENT_PROPAGATE;
        });
        this._connect(Main.overview, 'showing', () => this._clear());
        this._connect(Main.sessionMode, 'updated', () => this._clear());
        this._refreshMonitors();
        this._syncPanic();
        this._logDiagnostic('extension-enabled');
        this._leaseTimer = GLib.timeout_add_seconds(GLib.PRIORITY_DEFAULT, 1, () => {
            if (this._settings.get_boolean('active') && !this._leaseValid())
                this._stop('Controller heartbeat expired or invalid');
            this._panel.updateLease();
            return GLib.SOURCE_CONTINUE;
        });
        this._cancelGpuJokes = scheduleStartupGpuJoke(this._settings, joke => {
            if (!Main.sessionMode.isLocked) this._notify("Water Ripple · That's a joke", joke);
        });
    }

    _syncPanic() {
        if (this._panicRegistered) {
            Main.wm.removeKeybinding('panic');
            this._panicRegistered = false;
        }
        if (this._settings.get_boolean('panic-enabled')) {
            const action = Main.wm.addKeybinding('panic', this._settings,
                Meta.KeyBindingFlags.IGNORE_AUTOREPEAT,
                Shell.ActionMode.NORMAL | Shell.ActionMode.OVERVIEW,
                () => this._stop('Stopped by keyboard shortcut'));
            this._panicRegistered = action !== Meta.KeyBindingAction.NONE;
        }
        this._settings.set_boolean('panic-available', this._panicRegistered);
    }

    _cancelStart() {
        if (this._startTimer)
            GLib.source_remove(this._startTimer);
        this._startTimer = 0;
    }

    _refreshMonitors() {
        const selection = this._settings.get_strv(MONITOR_SELECTION_KEY);
        this._monitors = selectMonitors(this._effects.displays(), selection);
        for (const patch of [...this._patches]) {
            const previous = patch.monitor;
            if (!this._monitors.some(monitor => monitor.id === previous.id && monitor.x === previous.x &&
                monitor.y === previous.y && monitor.width === previous.width && monitor.height === previous.height &&
                monitor.scale === previous.scale))
                this._removePatch(patch);
        }
        if (this._startTimer || !this._settings.get_boolean('active'))
            return;
        if (this._monitors.length) {
            if (this._startPointerPolling()) this._settings.set_string('status', 'Active');
        } else {
            this._stopPointerPolling();
            this._settings.set_string('status', selection.length ? 'No selected monitor is connected' : 'No monitors selected');
        }
    }

    _monitorAt(x, y) {
        return this._monitors.find(monitor => x >= monitor.x && x < monitor.x + monitor.width &&
            y >= monitor.y && y < monitor.y + monitor.height);
    }

    _startPointerPolling() {
        if (this._pointerTimer)
            return true;
        const pressure = this._effects.memoryPressure();
        if (pressure) {
            this._stopForMemoryPressure(pressure);
            return false;
        }
        this._memoryWatch = this._effects.subscribePressure(event => this._stopForMemoryPressure(event));
        this._lastPressed = Boolean(global.get_pointer()[2] & Clutter.ModifierType.BUTTON1_MASK);
        // Wayland forwards application clicks before Clutter emits captured-event.
        // Read the cached pointer state only while active; never grab input.
        this._pointerTimer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, POINTER_POLL_MS, () => {
            const [x, y, modifiers] = global.get_pointer();
            const pressed = Boolean(modifiers & Clutter.ModifierType.BUTTON1_MASK);
            if (pressed && !this._lastPressed) {
                let source = global.stage.get_actor_at_pos(Clutter.PickMode.REACTIVE, x, y);
                outer: for (let actor = source; actor; actor = actor.get_parent()) {
                    for (const patch of this._patches) {
                        if (actor === patch.actor) {
                            source = patch.source;
                            break outer;
                        }
                    }
                }
                this._onClick(x, y, source);
            }
            this._lastPressed = pressed;
            return GLib.SOURCE_CONTINUE;
        });
        return true;
    }

    _stopForMemoryPressure(event) {
        console.warn(JSON.stringify({kind: 'guard.memory-pressure', app: 'WaterRipple', ...event}));
        this._stop('Stopped because system memory is low. Enable the effect manually to resume.');
    }

    _stopPointerPolling() {
        this._memoryWatch?.();
        this._memoryWatch = null;
        if (this._pointerTimer) {
            GLib.source_remove(this._pointerTimer);
            this._pointerTimer = 0;
        }
        this._lastPressed = false;
    }

    _connect(object, signal, handler) {
        const id = object.connect(signal, handler);
        this._signals.push([object, id]);
    }

    _leaseValid() {
        const remaining = this._settings.get_double('lease-until') - now();
        return remaining > 0 && remaining <= 8;
    }

    _diagnosticValues() {
        const values = this._values();
        for (const key of ['active', 'status', 'target', 'fps', 'patch-size',
            'max-waves', 'panic-enabled', 'panic-available'])
            values[key] = this._settings.get_value(key).deep_unpack();
        values.selectedMonitors = this._monitors.length;
        return values;
    }

    _queueDiagnostic() {
        if (this._diagnosticTimer)
            GLib.source_remove(this._diagnosticTimer);
        this._diagnosticTimer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 500, () => {
            this._diagnosticTimer = 0;
            this._logDiagnostic('settings-changed');
            return GLib.SOURCE_REMOVE;
        });
    }

    _logDiagnostic(event, details = {}) {
        if (this._diagnosticTimer) {
            GLib.source_remove(this._diagnosticTimer);
            this._diagnosticTimer = 0;
        }
        const values = this._diagnosticValues();
        const changed = {};
        if (this._diagnosticPrevious) {
            for (const [key, value] of Object.entries(values)) {
                if (value !== this._diagnosticPrevious[key])
                    changed[key] = [this._diagnosticPrevious[key], value];
            }
        }
        this._diagnosticPrevious = values;
        if (event === 'settings-changed' && !Object.keys(changed).length)
            return;
        console.log('Ripple: ' + JSON.stringify({event, active: values.active,
            status: values.status, target: values.target, fps: values.fps,
            ...details, ...(Object.keys(changed).length ? {changed} : {})}));
    }

    _values() {
        const values = {};
        for (const key of NUMBERS)
            values[key] = this._settings.get_double(key);
        for (const key of SWITCHES)
            values[key] = this._settings.get_boolean(key);
        return values;
    }

    _windowFromSource(source) {
        for (let actor = source; actor; actor = actor.get_parent()) {
            if (actor.meta_window)
                return actor;
        }
        return null;
    }

    _onClick(x, y, source) {
        if (this._startTimer || !this._settings.get_boolean('active') || !this._leaseValid() ||
            Main.overview.visible || Main.sessionMode.isLocked)
            return;
        const monitor = this._monitorAt(x, y);
        if (!monitor)
            return;
        const time = now();
        if (time - this._lastClick < 0.18)
            return;
        const target = this._settings.get_string('target');
        const windowActor = this._windowFromSource(source);
        const metaWindow = windowActor?.meta_window;
        const desktopWindow = metaWindow && (metaWindow.get_window_type() === Meta.WindowType.DESKTOP ||
            (metaWindow.get_wm_class() ?? '').toLowerCase().includes('rastersoft.ding'));
        if (metaWindow && !desktopWindow) {
            if (target === 'desktop' || ![Meta.WindowType.NORMAL, Meta.WindowType.DIALOG,
                Meta.WindowType.MODAL_DIALOG].includes(metaWindow.get_window_type()) ||
                metaWindow.is_fullscreen() || !metaWindow.showing_on_its_workspace())
                return;
            this._lastClick = time;
            this._addPatch(windowActor, x, y, false, monitor);
            return;
        }
        if (target === 'windows')
            return;
        // Do not react to clicks on panels, menus, docks or the lock screen.
        let onBackground = Boolean(desktopWindow);
        for (let actor = source; actor && !onBackground; actor = actor.get_parent())
            onBackground = actor === Main.layoutManager._backgroundGroup;
        if (!onBackground)
            return;
        const background = Main.layoutManager._backgroundGroup.get_children().find(actor => {
            const [ax, ay] = actor.get_transformed_position();
            const [w, h] = actor.get_transformed_size();
            return x >= ax && y >= ay && x < ax + w && y < ay + h;
        });
        if (background) {
            this._lastClick = time;
            this._addPatch(background, x, y, true, monitor);
        }
    }

    _addPatch(source, stageX, stageY, desktop, monitor = this._monitorAt(stageX, stageY)) {
        try {
            if (!monitor || source.scale_x !== 1 || source.scale_y !== 1 || source.opacity !== 255)
                return;
            const [ok, localX, localY] = source.transform_stage_point(stageX, stageY);
            if (!ok)
                return;
            const parent = source.get_parent();
            if (!parent)
                return;
            // These are stage-logical bounds. Skip animated/scaled actors until their
            // transform is a translation, so local cropping cannot cross monitor edges.
            const [sourceX, sourceY] = source.get_transformed_position();
            const [sourceWidth, sourceHeight] = source.get_transformed_size();
            if (Math.abs(sourceWidth - source.width) > 0.01 || Math.abs(sourceHeight - source.height) > 0.01 ||
                Math.abs(stageX - sourceX - localX) > 0.01 || Math.abs(stageY - sourceY - localY) > 0.01)
                return;
            const size = Math.min(512, this._settings.get_int('patch-size'));
            const viewport = {
                x: monitor.x - sourceX, y: monitor.y - sourceY, width: monitor.width, height: monitor.height,
            };
            const scale = Math.max(1, monitor.scale, source.get_resource_scale(),
                St.ThemeContext.get_for_stage(global.stage).scale_factor);
            const safeSize = safePatchSize(size, scale);
            if (safeSize < 16) {
                this._settings.set_string('status', 'Area exceeds the safety limit');
                return;
            }
            const crop = clipRipplePatch(source.width, source.height, localX, localY, viewport, safeSize);
            if (!crop)
                return;
            // Reserve a slot before allocating the new offscreen effect.
            while (this._patches.length >= this._settings.get_int('max-waves'))
                this._removePatch(this._patches[0]);
            const {left, top, width, height} = crop;
            const actor = new Clutter.Actor({
                width, height, x: source.x + left, y: source.y + top,
                reactive: false, clip_to_allocation: true,
            });
            // Track partial setup so the common stop path also destroys it on error.
            const patch = {actor, effect: null, source, monitor, born: now(), sourceSignals: [], desktop};
            this._patches.push(patch);
            actor.set_clip(0, 0, width, height);
            const clone = new Clutter.Clone({source, reactive: false, x: -left, y: -top});
            actor.add_child(clone);
            const effect = new RippleEffect(width, height, [localX - left, localY - top], this._values(), [
                viewport.x - left, viewport.y - top,
                viewport.x + viewport.width - left, viewport.y + viewport.height - top,
            ]);
            patch.effect = effect;
            actor.add_effect(effect);
            // Sibling of the source: cloning can never recurse into our own overlay.
            parent.insert_child_above(actor, source);
            patch.sourceSignals.push(source.connect('destroy', () => this._removePatch(patch)));
            patch.sourceSignals.push(source.connect('notify::allocation', () => this._removePatch(patch)));
            this._startAnimation();
        } catch (error) {
            this._stop('Effect stopped. ' + error.message);
            console.error('Ripple:', error);
        }
    }

    _startAnimation() {
        if (this._frameSubscription || !this._patches.length) return;
        this._previousFrame = now();
        this._pacer.setRate(this._settings.get_int('fps'));
        this._frameSubscription = this._effects.subscribeFrames(time => {
            try { this._tick(time); }
            catch (error) {
                this._stop('Animation stopped. ' + error.message);
                console.error('Ripple:', error);
            }
        });
    }

    _stopAnimation() {
        this._frameSubscription?.();
        this._frameSubscription = null;
    }

    _tick(time) {
        const delay = time - this._previousFrame;
        this._previousFrame = time;
        if (!this._leaseValid() || !this._settings.get_boolean('active')) {
            this._clear();
            return GLib.SOURCE_REMOVE;
        }
        if (delay > 0.25) {
            this._stop('Effect stopped after a compositor delay', {delayMs: Math.round(delay * 1000)}, true);
            return GLib.SOURCE_REMOVE;
        }
        this._lagCount = delay > 0.09 ? this._lagCount + 1 : Math.max(0, this._lagCount - 1);
        if (this._lagCount >= 3) {
            this._stop('Effect stopped after repeated compositor delays', {delayMs: Math.round(delay * 1000)}, true);
            return GLib.SOURCE_REMOVE;
        }
        // The guard above observes every native callback, not intentionally skipped frames.
        if (!this._pacer.shouldRender(time)) return GLib.SOURCE_CONTINUE;
        const lifetime = this._settings.get_double('lifetime');
        for (const patch of [...this._patches]) {
            const age = time - patch.born;
            if (age >= lifetime)
                this._removePatch(patch);
            else
                patch.effect.setAge(age);
        }
        if (!this._patches.length) {
            this._stopAnimation();
            return GLib.SOURCE_REMOVE;
        }
        return GLib.SOURCE_CONTINUE;
    }

    _removePatch(patch) {
        const index = this._patches.indexOf(patch);
        if (index < 0)
            return;
        this._patches.splice(index, 1);
        if (!this._patches.length) this._stopAnimation();
        for (const id of patch.sourceSignals)
            patch.source.disconnect(id);
        patch.actor.destroy();
    }

    _clear() {
        this._stopAnimation();
        for (const patch of [...this._patches])
            this._removePatch(patch);
        this._lagCount = 0;
    }

    _cancelRecovery() {
        if (this._recoveryTimer) {
            GLib.source_remove(this._recoveryTimer);
            this._recoveryTimer = 0;
        }
        this._recovery = null;
        if (this._settings.get_boolean('recovery-pending')) {
            this._settings.set_boolean('recovery-pending', false);
            if (!this._settings.get_boolean('active'))
                this._settings.set_string('status', 'Stopped');
        }
    }

    _beginRecovery() {
        const time = now();
        this._recoveryFailures = this._lastAutoRestart && time - this._lastAutoRestart < 300
            ? this._recoveryFailures + 1 : 1;
        const delay = retryDelay(this._recoveryFailures);
        this._recovery = new RecoveryPolicy(time, delay);
        this._settings.set_boolean('recovery-pending', true);
        this._settings.set_string('status', 'Paused for performance; waiting for the system to recover');
        this._recoveryTimer = GLib.timeout_add_seconds(GLib.PRIORITY_DEFAULT, 5, () => {
            if (!this._leaseValid()) {
                this._recoveryTimer = 0;
                this._stop('Controller heartbeat expired or invalid');
                return GLib.SOURCE_REMOVE;
            }
            let sample = null;
            try {
                const decoder = new TextDecoder();
                sample = readResourceSample(decoder.decode(GLib.file_get_contents('/proc/stat')[1]),
                    decoder.decode(GLib.file_get_contents('/proc/meminfo')[1]));
            } catch (error) {
                // Unavailable metrics must never cause an unsafe restart.
            }
            const time = now();
            if (this._recovery.sample(time, Main.sessionMode.isLocked ? null : sample)) {
                this._recoveryTimer = 0;
                this._lastAutoRestart = time;
                this._cancelRecovery();
                this._settings.set_boolean('active', true);
                this._notify('Ripple resumed', 'The system is stable and the effect is active again.');
                this._logDiagnostic('effect-auto-restarted');
                return GLib.SOURCE_REMOVE;
            }
            return GLib.SOURCE_CONTINUE;
        });
    }

    _stop(message, details = {}, performance = false) {
        this._cancelRecovery();
        const context = {reason: message, waves: this._patches.length,
            lagCount: this._lagCount,
            leaseRemainingMs: Math.round((this._settings.get_double('lease-until') - now()) * 1000),
            ...details};
        this._clear();
        this._settings.set_boolean('active', false);
        this._settings.set_string('status', message);
        this._logDiagnostic('effect-stopped', context);
        if (performance && this._settings.get_boolean('auto-restart') && this._leaseValid()) {
            this._beginRecovery();
            this._notify('Ripple paused', 'The desktop slowed down. Ripple will resume when the system is stable.');
        } else if (message !== 'Stopped by keyboard shortcut') {
            this._notify('Ripple stopped', message);
        }
    }

    _notify(title, message) {
        try { Main.notify(title, message); }
        catch (error) { console.warn('Ripple notification unavailable:', error.message); }
    }

    disable() {
        if (!this._cancelBetaWatch) return;
        this._cancelBetaWatch();
        this._cancelBetaWatch = null;
        this._releaseStop?.();
        this._releaseStop = null;
        this._cancelGpuJokes?.();
        this._cancelGpuJokes = null;
        this._cancelStart();
        this._cancelRecovery();
        this._stopPointerPolling();
        this._clear();
        this._effects.release();
        this._effects = null;
        if (this._panicRegistered)
            Main.wm.removeKeybinding('panic');
        this._settings.set_boolean('panic-available', false);
        if (this._leaseTimer)
            GLib.source_remove(this._leaseTimer);
        for (const [object, id] of this._signals)
            object.disconnect(id);
        this._signals = [];
        this._panel.destroy();
        this._panel = null;
        this._settings.set_boolean('active', false);
        this._logDiagnostic('extension-disabled');
        this._diagnosticPrevious = null;
        this._settings = null;
    }
}
