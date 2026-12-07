// SPDX-License-Identifier: MIT
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';

export const betaUpdatePage = 'https://github.com/umbertotechnopreneur/VibeKit/releases?q=nostalgia';
export const betaUpdateMessage = `This beta build has expired. Download an update to continue.\n${betaUpdatePage}`;

export function betaDeadline(directory) {
    try {
        const [, data] = directory.get_child('beta-expiry').load_contents(null);
        const value = new TextDecoder().decode(data).trim();
        return /^\d+$/.test(value) && Number.isSafeInteger(Number(value)) ? Number(value) : 0;
    } catch (error) {
        if (error.matches?.(Gio.IOErrorEnum, Gio.IOErrorEnum.NOT_FOUND)) return Infinity;
        return 0;
    }
}

function expired(deadline) {
    return Date.now() >= deadline * 1000;
}

// Returns null when already expired. The disposer is safe inside onExpired.
export function watchBeta(directory, onExpired) {
    const deadline = betaDeadline(directory);
    if (expired(deadline)) return null;
    if (deadline === Infinity) return () => {};
    let source = GLib.timeout_add_seconds(GLib.PRIORITY_DEFAULT, 15, () => {
        if (!expired(deadline)) return GLib.SOURCE_CONTINUE;
        source = 0;
        onExpired();
        return GLib.SOURCE_REMOVE;
    });
    return () => {
        if (source) GLib.source_remove(source);
        source = 0;
    };
}

export function guardBetaApplication(app, directory, product) {
    let notified = false;
    const stop = () => {
        if (notified) return;
        notified = true;
        try {
            const notice = new Gio.Notification();
            notice.set_title(`${product} update required`);
            notice.set_body(betaUpdateMessage);
            app.send_notification('nostalgia-beta-expired', notice);
        } finally {
            app.quit();
        }
    };
    const cancel = watchBeta(directory, stop);
    if (cancel) app.connect('shutdown', cancel);
    return () => {
        if (cancel && !notified) return true;
        stop();
        return false;
    };
}
