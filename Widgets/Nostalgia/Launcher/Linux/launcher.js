// SPDX-License-Identifier: MIT
import Adw from 'gi://Adw?version=1';
import GdkPixbuf from 'gi://GdkPixbuf';
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import Gtk from 'gi://Gtk?version=4.0';
import {guardBetaApplication} from './beta-expiry.js';

const ID = 'local.vibeware.Nostalgia';
const SOUND = 'local.vibeware.HardDriveSound';
const SHELL = 'org.gnome.Shell.Extensions';
const EXTENSIONS = '/org/gnome/Shell/Extensions';
const EXTENSION_ROOT = '/usr/share/gnome-shell/extensions';
const SITE = 'https://umbertogiacobbi.biz/';
const effectTimeoutSeconds = 20;
const products = [
    {id: 'sound', name: 'Retro Sound', icon: 'local.vibeware.RetroSound',
        tagline: 'The sounds of old PCs'},
    {id: 'retro-terminal', name: 'Retro Terminal', icon: 'local.vibeware.RetroTerminal',
        tagline: 'Phosphor and scanlines on your desktop'},
    {id: 'vignette', name: 'Vignette', icon: 'local.vibeware.Vignette',
        tagline: 'A soft frame around your screen'},
    {id: 'ripple', name: 'Water Ripple', icon: 'local.vibeware.WaterRipple',
        tagline: 'A ripple with every click'},
    {id: 'crt-degauss', name: 'CRT Degauss', icon: 'local.vibeware.CrtDegauss',
        tagline: 'The thrill of the cathode-ray tube'},
];

function remainingMs(operation) {
    if (operation.cancellable.is_cancelled()) throw Error('The launcher was closed.');
    const ms = Math.ceil((operation.deadline - GLib.get_monotonic_time()) / 1000);
    if (ms <= 0) throw Error(`State not confirmed within ${effectTimeoutSeconds} seconds.`);
    return ms;
}

function shellCall(method, args, operation) {
    const timed = operation.deadline !== undefined;
    const timeout = timed ? remainingMs(operation) : 2000;
    return new Promise((resolve, reject) => {
        Gio.DBus.session.call(SHELL, EXTENSIONS, SHELL, method, args, null,
            Gio.DBusCallFlags.NONE, timeout, operation.cancellable, (connection, result) => {
                try {
                    if (timed) remainingMs(operation);
                    resolve(connection.call_finish(result).recursiveUnpack()[0]);
                } catch (error) { reject(error); }
            });
    });
}

function sleep(ms) {
    return new Promise(resolve => GLib.timeout_add(GLib.PRIORITY_DEFAULT, ms, () => {
        resolve();
        return GLib.SOURCE_REMOVE;
    }));
}

async function until(read, expected, operation) {
    for (;;) {
        remainingMs(operation);
        const state = await read();
        const remaining = remainingMs(operation);
        if (state === expected) return;
        await sleep(Math.min(200, remaining));
    }
}

function effectBackend(product) {
    if (product.id === 'sound') {
        const executable = '/usr/bin/vibeware-retro-sound';
        return {
            installed: GLib.file_test(executable, GLib.FileTest.IS_EXECUTABLE),
            open: () => Gio.Subprocess.new([executable, '--panel-only'], Gio.SubprocessFlags.NONE),
            set: enabled => Gio.Subprocess.new([executable, enabled ? '--enable-effect' : '--disable-effect'],
                Gio.SubprocessFlags.NONE),
        };
    }
    const uuid = product.id + '@vibeware.local';
    const controller = EXTENSION_ROOT + '/' + uuid + '/control.js';
    const schema = Gio.SettingsSchemaSource.get_default()?.lookup('org.gnome.shell.extensions.vibeware-' + product.id, true);
    const settings = schema ? Gio.Settings.new_full(schema, null, null) : null;
    const launch = argument => Gio.Subprocess.new(['gjs', '-m', controller, argument], Gio.SubprocessFlags.NONE);
    const identifier = new GLib.Variant('(s)', [uuid]);
    const info = operation => shellCall('GetExtensionInfo', identifier, operation);
    return {
        uuid,
        info,
        installed: Boolean(settings) && GLib.file_test(controller, GLib.FileTest.IS_REGULAR),
        open: () => launch('--open'),
        read: extension => extension?.state === 1 && settings?.get_boolean('active'),
        async set(enabled, operation) {
            if (product.id === 'ripple') {
                launch(enabled ? '--enable-effect' : '--disable-effect');
                return;
            }
            if (enabled && (await info(operation)).state !== 1) {
                if (!await shellCall('EnableExtension', identifier, operation))
                    throw Error('GNOME could not load the extension.');
                await until(async () => (await info(operation)).state === 1, true, operation);
            }
            remainingMs(operation);
            if (!settings.set_boolean('active', enabled)) throw Error('GNOME could not change the effect setting.');
        },
    };
}

function autostartPreference() {
    const folder = GLib.build_filenamev([GLib.get_user_config_dir(), 'autostart']);
    const file = Gio.File.new_for_path(GLib.build_filenamev([folder, ID + '.desktop']));
    return {
        read: () => file.query_exists(null),
        set(enabled) {
            if (!enabled && !file.query_exists(null)) return;
            if (!enabled) {
                file.delete(null);
                return;
            }
            if (GLib.mkdir_with_parents(folder, 0o700) !== 0) throw Error('Could not create the autostart directory.');
            const entry = '[Desktop Entry]\nType=Application\nName=Nostalgia\n'
                + 'Exec=/usr/bin/vibeware-nostalgia\nTryExec=/usr/bin/vibeware-nostalgia\nOnlyShowIn=GNOME;\n';
            file.replace_contents(new TextEncoder().encode(entry), null, false,
                Gio.FileCreateFlags.PRIVATE | Gio.FileCreateFlags.REPLACE_DESTINATION, null);
        },
    };
}

function showLauncher(application) {
    const window = new Adw.ApplicationWindow({application, title: 'Nostalgia', default_width: 570, default_height: 485});
    const scroller = new Gtk.ScrolledWindow({hscrollbar_policy: Gtk.PolicyType.NEVER});
    const toolbar = new Adw.ToolbarView({content: scroller});
    toolbar.add_top_bar(new Adw.HeaderBar());
    const column = new Gtk.Box({orientation: Gtk.Orientation.VERTICAL, spacing: 8, margin_top: 12,
        margin_bottom: 8, margin_start: 12, margin_end: 12});
    const toast = new Adw.ToastOverlay({child: column});
    scroller.set_child(toast);
    window.set_content(toolbar);
    const notice = message => toast.add_toast(new Adw.Toast({title: message}));
    let open = true;
    let checking = false;
    let sound = null;
    let closing = false;
    let exitReady = false;
    const lifetime = new Gio.Cancellable();
    const transitions = new Set();
    const revealers = [];
    function later(ms, callback) {
        const source = GLib.timeout_add(GLib.PRIORITY_DEFAULT, ms, () => {
            transitions.delete(source);
            callback();
            return GLib.SOURCE_REMOVE;
        });
        transitions.add(source);
    }
    function animate(show) {
        const ordered = show ? revealers : [...revealers].reverse();
        ordered.forEach((item, i) => later(1 + i * 45, () => { item.reveal_child = show; }));
    }
    const session = Gio.DBus.session;
    const soundWatch = Gio.bus_watch_name_on_connection(session, SOUND, Gio.BusNameWatcherFlags.NONE,
        () => { sound = Gio.DBusActionGroup.get(session, SOUND, '/local/vibeware/HardDriveSound'); },
        () => { sound = null; });

    const rows = products.map(product => {
        const backend = effectBackend(product);
        const card = new Adw.ActionRow({title: product.name, subtitle: product.tagline});
        card.add_prefix(new Gtk.Image({icon_name: product.icon, pixel_size: 34}));
        const toggle = new Gtk.Switch({valign: Gtk.Align.CENTER, sensitive: backend.installed});
        toggle.update_property([Gtk.AccessibleProperty.LABEL], [product.name]);
        const menu = new Gtk.MenuButton({icon_name: 'view-more-symbolic', tooltip_text: 'Options for ' + product.name,
            valign: Gtk.Align.CENTER, sensitive: backend.installed});
        const popover = new Gtk.Popover();
        const actions = new Gtk.Box({orientation: Gtk.Orientation.VERTICAL, spacing: 4});
        const change = new Gtk.Button({label: 'Enable', css_classes: ['flat']});
        const panel = new Gtk.Button({label: 'Open panel', css_classes: ['flat']});
        actions.append(change);
        actions.append(panel);
        popover.set_child(actions);
        menu.set_popover(popover);
        card.add_suffix(toggle);
        card.add_suffix(menu);
        const list = new Gtk.ListBox({selection_mode: Gtk.SelectionMode.NONE, css_classes: ['boxed-list']});
        list.append(card);
        const revealer = new Gtk.Revealer({child: list, transition_type: Gtk.RevealerTransitionType.CROSSFADE,
            transition_duration: 150, reveal_child: !Gtk.Settings.get_default().gtk_enable_animations});
        revealers.push(revealer);
        column.append(revealer);
        let displaying = false;
        const row = {backend, busy: false, revision: 0, confirmed: false, read(extension) {
            return backend.read ? Boolean(backend.read(extension)) : sound?.get_action_state('effect-state')?.get_boolean() ?? false;
        }, show(state) {
            row.confirmed = state;
            displaying = true;
            toggle.set_active(state);
            displaying = false;
            change.label = state ? 'Disable' : 'Enable';
        }};
        const set = async enabled => {
            if (!open || row.busy || !backend.installed) return;
            row.busy = true;
            row.revision++;
            menu.sensitive = toggle.sensitive = false;
            const operation = {cancellable: lifetime, deadline: GLib.get_monotonic_time() + effectTimeoutSeconds * 1_000_000};
            try {
                await backend.set(enabled, operation);
                await until(async () => row.read(backend.info ? await backend.info(operation) : null), enabled, operation);
                if (open) row.show(enabled);
            } catch (error) {
                if (open) {
                    row.show(row.confirmed);
                    notice(product.name + ': ' + error.message);
                }
            } finally {
                row.busy = false;
                if (open) {
                    menu.sensitive = toggle.sensitive = true;
                    void refresh();
                }
            }
        };
        toggle.connect('notify::active', () => {
            if (!displaying) void set(toggle.active);
        });
        change.connect('clicked', () => { popover.popdown(); void set(!toggle.active); });
        panel.connect('clicked', () => {
            popover.popdown();
            try { backend.open(); }
            catch (error) { notice(product.name + ': ' + error.message); }
        });
        return row;
    });

    async function refresh() {
        if (!open || checking) return;
        checking = true;
        const revisions = rows.map(row => row.revision);
        let extensions;
        try { extensions = await shellCall('ListExtensions', null, {cancellable: lifetime}); }
        catch (error) { if (open) console.warn(error.message); }
        if (open) rows.forEach((row, i) => {
            if (!row.busy && row.revision === revisions[i] && (!row.backend.uuid || extensions))
                row.show(row.read(extensions?.[row.backend.uuid]));
        });
        checking = false;
    }

    const preference = autostartPreference();
    const startup = new Gtk.CheckButton({label: 'Start Nostalgia at sign-in', active: preference.read()});
    let syncing = false;
    startup.connect('toggled', () => {
        if (syncing) return;
        try { preference.set(startup.active); }
        catch (error) {
            notice(error.message);
            syncing = true;
            startup.active = preference.read();
            syncing = false;
        }
    });
    const website = new Gtk.LinkButton({uri: SITE, label: 'UmbertoGiacobbi.biz'});
    const mark = GdkPixbuf.Pixbuf.new_from_file_at_scale('/usr/share/vibeware-nostalgia/VibeWare.png', 24, 24, true);
    const manifesto = new Gtk.LinkButton({uri: SITE + 'vibeware/manifesto/', tooltip_text: 'VibeWare manifesto'});
    manifesto.set_child(Gtk.Image.new_from_pixbuf(mark));
    manifesto.update_property([Gtk.AccessibleProperty.LABEL], ['VibeWare manifesto']);
    toolbar.add_bottom_bar(new Gtk.CenterBox({margin_start: 12, margin_end: 12, margin_top: 4,
        margin_bottom: 6, start_widget: startup, center_widget: website, end_widget: manifesto}));
    const narrow = Adw.Breakpoint.new(Adw.BreakpointCondition.parse('max-width: 450px'));
    narrow.connect('apply', () => { website.visible = false; });
    narrow.connect('unapply', () => { website.visible = true; });
    window.add_breakpoint(narrow);

    const timer = GLib.timeout_add_seconds(GLib.PRIORITY_DEFAULT, 1, () => {
        void refresh();
        return GLib.SOURCE_CONTINUE;
    });
    window.connect('close-request', () => {
        if (closing) return !exitReady;
        closing = true;
        open = false;
        lifetime.cancel();
        GLib.source_remove(timer);
        Gio.bus_unwatch_name(soundWatch);
        for (const source of transitions) GLib.source_remove(source);
        transitions.clear();
        if (!Gtk.Settings.get_default().gtk_enable_animations) return false;
        animate(false);
        later(160 + (revealers.length - 1) * 45, () => {
            exitReady = true;
            window.close();
        });
        return true;
    });
    window.present();
    if (Gtk.Settings.get_default().gtk_enable_animations) animate(true);
    void refresh();
}

const application = new Adw.Application({application_id: ID});
const betaAllowed = guardBetaApplication(application, Gio.File.new_for_uri(import.meta.url).get_parent(), 'Nostalgia');
application.connect('activate', () => {
    if (!betaAllowed()) return;
    if (application.active_window) application.active_window.present();
    else showLauncher(application);
});
application.run(['vibeware-nostalgia', ...ARGV]);
