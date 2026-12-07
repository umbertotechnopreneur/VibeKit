// SPDX-License-Identifier: MIT
import Adw from 'gi://Adw';
import Gtk from 'gi://Gtk?version=4.0';
import {betaUpdatePage, watchBeta} from '../beta-expiry.js';

export function betaPreferencesAllowed(window, directory) {
    const cancel = watchBeta(directory, () => window.close());
    if (cancel) {
        window.connect('close-request', () => {
            cancel();
            return false;
        });
        return true;
    }

    const page = new Adw.PreferencesPage({title: 'Update required'});
    const group = new Adw.PreferencesGroup({title: 'This beta build has expired',
        description: 'Download an update to continue.'});
    group.add(new Gtk.LinkButton({label: 'Download the update', uri: betaUpdatePage}));
    page.add(group);
    window.add(page);
    return false;
}
