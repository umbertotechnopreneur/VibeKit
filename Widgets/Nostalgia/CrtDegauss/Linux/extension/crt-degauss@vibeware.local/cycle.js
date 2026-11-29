// SPDX-License-Identifier: MIT
export const DEGAUSS_SECONDS = 1.8;

export class MagnetizationCycle {
    start(now, minutes) {
        this.started = now;
        this.minutes = minutes;
        this.degaussing = false;
        this.atMaximum = false;
    }

    degauss(now, minutes) {
        if (this.degaussing) return false;
        this.beforeDegauss = this.atMaximum ? 1 : smooth(this._progress(now, minutes));
        this.degaussStarted = now;
        this.degaussing = true;
        return true;
    }

    showNow() {
        if (this.degaussing) return false;
        this.atMaximum = true;
        return true;
    }

    sample(now, minutes) {
        if (this.degaussing) {
            const progress = Math.max(0, (now - this.degaussStarted) / DEGAUSS_SECONDS);
            if (progress < 1) {
                return {amount: this.beforeDegauss * (1 - smooth(progress)), pulse: progress,
                    remaining: 0, due: false, notify: false};
            }
            this.start(now, minutes);
        }
        const progress = this.atMaximum ? 1 : this._progress(now, minutes);
        const due = progress >= 1;
        const notify = due && !this.atMaximum;
        this.atMaximum = due;
        const remaining = due ? 0 : Math.max(0, this.started + minutes * 60 - now);
        return {amount: smooth(progress), pulse: -1, remaining, due, notify};
    }

    _progress(now, minutes) {
        const progress = Math.min(1, Math.max(0, (now - this.started) / (this.minutes * 60)));
        if (this.minutes !== minutes)
            this.started = now - progress * minutes * 60;
        this.minutes = minutes;
        return progress;
    }
}

function smooth(t) {
    return t * t * (3 - 2 * t);
}
