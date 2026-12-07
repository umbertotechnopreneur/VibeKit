// SPDX-License-Identifier: MIT
import {ExtensionPreferences} from 'resource:///org/gnome/Shell/Extensions/js/extensions/prefs.js';
import {betaPreferencesAllowed} from './shared/ui/beta-preferences.js';
import {buildPreferences} from './preferences-ui.js';

export default class VignettePreferences extends ExtensionPreferences {
    fillPreferencesWindow(window) {
        if (betaPreferencesAllowed(window, this.dir)) buildPreferences(window, this.getSettings());
    }
}
