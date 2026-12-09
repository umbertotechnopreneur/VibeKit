// SPDX-License-Identifier: MIT
/* VBWR B
 *
 * Project: HelpMe
 * Repository: https://github.com/umbertotechnopreneur/PromptMeUp
 * Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
 *
 * VibeWare: Human intent, AI execution, and plenty of tokens
 * Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
 *
 * Modified with AI: OpenAI Codex; added this header on 2026-10-10.
 * Human guidance: Umberto Giacobbi; requested VibeWare branding.
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT - see LICENSE
 *
 * VBWR E */


using HelpMe.Services;
using Spectre.Console;

namespace HelpMe.Views;

/// <summary>Owns the disposable alternate-buffer lifecycle shared by fullscreen terminal surfaces.</summary>
internal static class FullscreenViewport
{

    #region Methods

    /// <summary>Checks whether the active terminal can safely host an interactive alternate-buffer surface.</summary>
    internal static bool CanUse(IAnsiConsole console)
    {
        ArgumentNullException.ThrowIfNull(console);

        return console.Profile.Capabilities.Ansi && console.Profile.Capabilities.AlternateBuffer
            && console.Profile.Capabilities.Interactive && console.Profile.Out.IsTerminal
            && !Console.IsInputRedirected && !Console.IsOutputRedirected
            && console.Profile.Width >= 60 && console.Profile.Height >= 20;
    }

    /// <summary>Runs an interaction in the alternate buffer while always restoring the cursor and terminal style.</summary>
    internal static void Run(IAnsiConsole console, Action interaction)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(interaction);
        console.AlternateScreen(() =>
        {
            console.Cursor.Hide();

            try
            {
                interaction();
            }
            finally
            {
                console.WriteAnsi(writer => writer.ResetStyle());
                console.Cursor.Show();
            }
        });
    }

    /// <summary>Opens an alternate buffer for a dialog that spans asynchronous work.</summary>
    internal static IDisposable Open(IAnsiConsole console)
    {
        ArgumentNullException.ThrowIfNull(console);
        console.WriteAnsi("\u001b[?1049h");
        console.Cursor.Hide();
        return new AlternateBuffer(console);
    }

    /// <summary>Moves to the top of the disposable surface and clears it only when its frame or theme changed.</summary>
    internal static FullscreenFrame BeginFrame(IAnsiConsole console, FullscreenFrame? previous)
    {
        ArgumentNullException.ThrowIfNull(console);
        var frame = new FullscreenFrame(console.Profile.Width, console.Profile.Height, TerminalTheme.Current.Id);

        console.WriteAnsi(writer =>
        {
            if (!previous.HasValue || previous.Value != frame)
            {
                // The caller is already inside the alternate buffer, so this cannot erase user scrollback.
                writer.Background(Style.Parse(TerminalTheme.Background).Foreground);
                writer.EraseInDisplay(2);
            }

            writer.CursorHome();
        });

        return frame;
    }

    /// <summary>Returns to the original terminal buffer after an asynchronous dialog.</summary>
    private sealed class AlternateBuffer(IAnsiConsole console) : IDisposable
    {
        private bool _disposed;

        /// <summary>Restores the original screen, cursor and terminal style once.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { console.WriteAnsi(writer => writer.ResetStyle()); }
            finally
            {
                console.WriteAnsi("\u001b[?1049l");
                console.Cursor.Show();
            }
        }
    }

    #endregion
}

/// <summary>Identifies the terminal shape and visual theme used for the most recent fullscreen render.</summary>
internal readonly record struct FullscreenFrame(int Width, int Height, string Theme);

/// <summary>Waits for one key while preserving a pending read across resize and numeric-shortcut timeouts.</summary>
internal sealed class FullscreenInput(IAnsiConsole console, ILocalizationService text, TerminalInputReader? reader = null)
{

    #region Fields

    private Task<ConsoleKeyInfo?>? _pendingRead;

    #endregion

    #region Methods

    /// <summary>Reads one key, repaints on resize, and returns null when a caller-owned deadline expires.</summary>
    internal ConsoleKeyInfo? ReadKey(Action repaint, DateTimeOffset? deadline = null,
        CancellationToken cancellationToken = default, bool allowEndOfInput = false)
    {
        ArgumentNullException.ThrowIfNull(repaint);
        cancellationToken.ThrowIfCancellationRequested();
        var pending = _pendingRead ??= ReadKeyAsync(cancellationToken);
        var dimensions = (console.Profile.Width, console.Profile.Height);

        while (!pending.IsCompleted)
        {
            var remaining = deadline is { } value ? value - DateTimeOffset.UtcNow : TimeSpan.FromMilliseconds(100);

            if (remaining <= TimeSpan.Zero)
            {
                return null;
            }

            Task.WhenAny(pending, Task.Delay(TimeSpan.FromMilliseconds(Math.Min(100, remaining.TotalMilliseconds)),
                cancellationToken)).GetAwaiter().GetResult();
            cancellationToken.ThrowIfCancellationRequested();
            var current = (console.Profile.Width, console.Profile.Height);

            if (current != dimensions)
            {
                dimensions = current;
                repaint();
            }
        }

        _pendingRead = null;

        var key = pending.GetAwaiter().GetResult();
        return key.HasValue || allowEndOfInput ? key : throw new IOException(text.Text("Form.EndOfInput"));
    }

    /// <summary>Forgets a completed surface's key task before the next independent interaction starts.</summary>
    internal void Reset() => _pendingRead = null;

    #endregion

    #region Implementation

    /// <summary>Lets each fullscreen view handle Escape while preserving global shutdown cancellation.</summary>
    private async Task<ConsoleKeyInfo?> ReadKeyAsync(CancellationToken cancellationToken)
    {
        if (reader is null)
        {
            return console.Input is EscapeAwareConsoleInput wrapped
                ? await wrapped.ReadRawKeyAsync(true, cancellationToken).ConfigureAwait(false)
                : await console.Input.ReadKeyAsync(true, cancellationToken).ConfigureAwait(false);
        }

        while (true)
        {
            var input = await reader.ReadAsync().ConfigureAwait(false);

            if (input.Key is { } key) return key;
        }
    }

    #endregion
}
