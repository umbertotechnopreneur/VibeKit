// SPDX-License-Identifier: MIT
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import vm from 'node:vm';

const source = readFileSync(new URL('../beta-expiry.js', import.meta.url), 'utf8')
    .replace(/^import .*;\r?\n/gm, '')
    .replaceAll('export const ', 'const ')
    .replaceAll('export function ', 'function ');
let now = 1_000_000;
let nextTimer = 0;
const timers = new Map();
const GLib = {
    PRIORITY_DEFAULT: 0,
    SOURCE_CONTINUE: true,
    SOURCE_REMOVE: false,
    timeout_add_seconds(_priority, interval, callback) {
        assert.equal(interval, 15);
        timers.set(++nextTimer, callback);
        return nextTimer;
    },
    source_remove(id) { timers.delete(id); },
};
const Gio = {
    IOErrorEnum: {NOT_FOUND: 'not-found'},
    Notification: class {
        set_title(value) { this.title = value; }
        set_body(value) { this.body = value; }
    },
};
const {betaDeadline, watchBeta, guardBetaApplication} = vm.runInNewContext(
    `${source}\n({betaDeadline, watchBeta, guardBetaApplication});`,
    {Gio, GLib, TextDecoder, Date: {now: () => now}},
);
const directory = contents => ({get_child(name) {
    assert.equal(name, 'beta-expiry');
    return {load_contents() {
        if (contents === null) {
            const error = new Error('file not found');
            error.matches = (_domain, code) => code === Gio.IOErrorEnum.NOT_FOUND;
            throw error;
        }
        return [true, new TextEncoder().encode(contents)];
    }};
}});

for (const [description, value] of [
    ['missing', null], ['empty', ''], ['invalid', 'not-a-date'],
    ['signed', '+2000'], ['underscores', '2_000'],
    ['unsafe integer', '9007199254740992'], ['expired', '999'],
    ['at deadline', '1000'],
]) {
    const dir = directory(value);
    assert.equal(watchBeta(dir, () => assert.fail('already expired')), null, description);
    const notices = [];
    const app = {quitCount: 0, send_notification(_id, notice) { notices.push(notice); },
        quit() { this.quitCount++; }, connect() { assert.fail('no timer expected'); }};
    assert.equal(guardBetaApplication(app, dir, 'Nostalgia')(), false, description);
    assert.equal(app.quitCount, 1, description);
    assert.match(notices[0].body, /https:\/\/github\.com\//, description);
}

assert.equal(betaDeadline(directory(' 2000\n')), 2000);
let expirations = 0;
const cancel = watchBeta(directory('2000'), () => expirations++);
assert.equal(typeof cancel, 'function');
assert.equal(timers.size, 1);
const tick = [...timers.values()][0];
assert.equal(tick(), GLib.SOURCE_CONTINUE);
assert.equal(expirations, 0);
now = 2_000_000;
assert.equal(tick(), GLib.SOURCE_REMOVE);
assert.equal(expirations, 1);
cancel();

console.log('PASS Linux beta expiration checks');
