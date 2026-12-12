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


using Spectre.Console;

namespace HelpMe.Views;

/// <summary>Places an active prompt near the terminal bottom without replacing the normal scrollback buffer.</summary>
internal static class TerminalPromptDock
{

    #region Methods

    /// <summary>Adds only the space needed for a prompt, with an opt-out for surfaces that keep their own layout.</summary>
    internal static void Align(IAnsiConsole console, int reservedRows, bool enabled = true)
    {
        var blankRows = PaddingRows(console, reservedRows, enabled);
        for (var index = 0; index < blankRows; index++)
        {
            console.WriteLine();
        }
    }

    /// <summary>Positions an erasable prompt without adding its temporary gap to the conversation.</summary>
    internal static IDisposable PlaceTemporarily(IAnsiConsole console, int reservedRows)
    {
        var rows = PaddingRows(console, checked(reservedRows + 1), enabled: console.Profile.Capabilities.Ansi);
        var size = (console.Profile.Width, console.Profile.Height);
        if (rows > 0) console.WriteAnsi(writer => writer.CursorDown(rows));
        return new TemporaryPlacement(console, rows, size);
    }

    /// <summary>Reclaims the visible rows immediately above the cursor, including rows rewrapped by a resize.</summary>
    internal static void EraseTransientRows(IAnsiConsole console, IEnumerable<int> paintedCellWidths)
    {
        var width = Math.Max(1, console.Profile.Width);
        var rows = paintedCellWidths.Sum(cells => 1 + (Math.Max(1, cells) - 1) / width);
        rows = Math.Min(rows, RowsAboveCursor(console));
        if (rows == 0) return;

        console.WriteAnsi(writer =>
        {
            writer.CursorUp(rows);
            writer.Write("\r");

            for (var row = 0; row < rows; row++)
            {
                writer.EraseInLine(2);
                if (row + 1 < rows) writer.CursorDown(1);
            }

            if (rows > 1) writer.CursorUp(rows - 1);
        });
    }

    /// <summary>Bounds cursor movement to visible rows without issuing a terminal input query.</summary>
    private static int RowsAboveCursor(IAnsiConsole console)
    {
        var limit = Math.Max(0, console.Profile.Height - 1);
        if (!OperatingSystem.IsWindows() || Console.IsOutputRedirected) return limit;

        try
        {
            return Math.Clamp(Console.CursorTop - Console.WindowTop, 0, limit);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or PlatformNotSupportedException)
        {
            return limit;
        }
    }

    /// <summary>Measures how far an active prompt can move down without passing the bottom of the window.</summary>
    private static int PaddingRows(IAnsiConsole console, int reservedRows, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reservedRows);

        if (!enabled || Console.IsOutputRedirected || Console.IsInputRedirected)
        {
            return 0;
        }

        try
        {
            var height = Math.Min(console.Profile.Height, Console.WindowHeight);
            var row = Console.CursorTop - Console.WindowTop;

            if (height < 8 || row < 0 || row >= height)
            {
                return 0;
            }

            return Math.Max(0, height - Math.Min(reservedRows, height) - row);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or PlatformNotSupportedException)
        {
            // Cursor position is unavailable in some terminals; retain the ordinary flowing prompt there.
            return 0;
        }
    }

    /// <summary>Returns to the conversation after the caller erases its temporary rows.</summary>
    private sealed class TemporaryPlacement(IAnsiConsole console, int rows, (int Width, int Height) size) : IDisposable
    {
        private bool _disposed;

        /// <summary>Restores the anchor once while the terminal geometry still matches the placement.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (rows > 0 && size == (console.Profile.Width, console.Profile.Height))
                console.WriteAnsi(writer => writer.CursorUp(rows));
        }
    }

    #endregion
}
