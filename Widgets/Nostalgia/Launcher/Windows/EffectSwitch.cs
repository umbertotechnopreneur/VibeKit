// SPDX-License-Identifier: MIT
using Tools.Widgets;

namespace VibeWare.Nostalgia;

internal static class EffectSwitch
{
    internal static async Task<EffectState?> RestoreAsync(string product, bool? remembered, Func<bool> isRunning,
        Action startBackground, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (remembered is not bool enabled) return null;
        if (!enabled && !isRunning()) return EffectState.Off;
        var expected = enabled ? EffectState.On : EffectState.Off;
        if (await EffectControl.ReadAsync(product, token).ConfigureAwait(false) == expected) return expected;
        return await SetAsync(product, enabled, isRunning, startBackground, token).ConfigureAwait(false);
    }

    internal static async Task<EffectState> SetAsync(string product, bool enable, Func<bool> isRunning,
        Action startBackground, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var reply = await EffectControl.SendCommandAsync(product, enable, 80, token).ConfigureAwait(false);
        bool started = false;
        while (!reply.Connected)
        {
            token.ThrowIfCancellationRequested();
            if (!isRunning())
            {
                if (!enable) return EffectState.Off;
                if (started) return EffectState.Unavailable;
                startBackground();
                started = true;
            }

            // A separate Windows startup invocation may exit to let the launcher
            // take over. Start our own host once if that process leaves without a pipe.
            reply = await EffectControl.SendCommandAsync(product, enable, 500, token).ConfigureAwait(false);
        }

        if (reply.Acknowledged) return reply.State;

        // The effect may already have applied the command before losing the reply.
        // Only read back its state so that a click never runs the engine transition twice.
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var state = await EffectControl.ReadAsync(product, token).ConfigureAwait(false);
            if (state != EffectState.Unavailable) return state;
            if (!isRunning()) return enable ? EffectState.Unavailable : EffectState.Off;
            await Task.Delay(100, token).ConfigureAwait(false);
        }
    }
}
