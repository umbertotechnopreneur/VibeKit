// SPDX-License-Identifier: MIT
import {ExtensionPreferences} from 'resource:///org/gnome/Shell/Extensions/js/extensions/prefs.js';
import {betaPreferencesAllowed} from './shared/ui/beta-preferences.js';
import {buildPreferences} from './preferences-ui.js';

export default class Preferences extends ExtensionPreferences {
    fillPreferencesWindow(window) {
        if (!betaPreferencesAllowed(window, this.dir)) return;
        buildPreferences(window, this.getSettings());
    }
}
