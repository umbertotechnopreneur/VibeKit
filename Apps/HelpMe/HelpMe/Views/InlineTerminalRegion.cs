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
 * Modified with AI: OpenAI Codex.
 * Human guidance: Keep command review and execution in the conversation.
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT - see LICENSE
 *
 * VBWR E */

using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Owns a temporary run of lines at the end of the main terminal buffer.</summary>
internal sealed class InlineTerminalRegion(IAnsiConsole console)
{
    private Segment[][] _painted = [];
    private (int Width, int Height) _size;
    private int _clippedRows;

    internal (int Width, int Height) Size => (console.Profile.Width, console.Profile.Height);

    internal bool Current => _painted.Length != 0 && _size == Size;

    /// <summary>Wraps styled content into safe physical rows, never passing child control sequences through.</summary>
    internal static IEnumerable<Segment[]> Lines(IRenderable content, RenderOptions options, int width)
    {
        var segments = content.Render(options, width);
        foreach (var line in Segment.SplitLines(segments))
            yield return Segment.Truncate(line.Where(cell => !cell.IsControlCode && !cell.IsLineBreak), width).ToArray();
    }

    /// <summary>Paints rows that were laid out for the supplied viewport, keeping the cursor anchored at the first row.</summary>
    internal void Paint(IEnumerable<Segment[]> rows, (int Width, int Height) size)
    {
        var height = Math.Max(1, size.Height - 1);
        var width = Math.Max(1, size.Width - 1);
        var next = rows.Take(height).Select(row => Segment.Truncate(row, width).ToArray()).ToArray();
        if (next.Length != 0 && size != Size) return;

        var resize = size != _size;
        if (resize && _painted.Length > 0 && OperatingSystem.IsWindows() && console.Profile.Out.IsTerminal
            && !Console.IsOutputRedirected && Console.BufferHeight > size.Height)
        {
            // After reflow conhost can leave the cursor above its virtual viewport. Re-anchor before VT erases snap down.
            try { Console.SetCursorPosition(0, Console.CursorTop); }
            catch (ArgumentOutOfRangeException) when (size != Size) { return; }
            if (size != Size) return;
        }
        var oldCount = resize ? _painted.Sum(row => Math.Max(1,
            (row.Sum(cell => cell.CellCount()) + size.Width - 1) / Math.Max(1, size.Width))) : _painted.Length;
        // Remember the extent hidden by a vertical shrink until those terminal rows are reachable again.
        var extent = resize ? Math.Max(_clippedRows, oldCount) : oldCount;
        var stale = Math.Min(Math.Max(1, size.Height), extent);
        if (resize || next.Length == 0) _clippedRows = next.Length != 0 && extent > size.Height ? extent : 0;
        var output = new List<Segment>();
        var position = 0;
        for (var row = 0; row < next.Length; row++)
        {
            if (!resize && row < _painted.Length && Equal(_painted[row], next[row])) continue;
            // Allocate new rows with line feeds so normal terminal scrollback remains intact.
            while (position < row)
            {
                output.Add(Segment.Control("\r\n"));
                position++;
            }
            output.Add(Segment.Control("\r\u001b[2K"));
            output.AddRange(next[row]);
        }

        if (position > 0) output.Add(Segment.Control($"\u001b[{position}A"));
        if (output.Count > 0) output.Add(Segment.Control("\r"));
        if (stale > next.Length)
        {
            // A shrunk viewport may have fewer rows below the anchor. Never scroll while erasing.
            output.Add(Segment.Control("\u001b7"));
            if (next.Length > 0) output.Add(Segment.Control($"\u001b[{next.Length}B"));
            for (var row = next.Length; row < stale; row++)
            {
                if (row > next.Length) output.Add(Segment.Control("\u001b[1B"));
                output.Add(Segment.Control("\u001b[2K"));
            }
            output.Add(Segment.Control("\u001b8"));
        }

        if (output.Count > 0) console.Write(new Frame(output));
        _size = size;
        _painted = next;
    }

    /// <summary>Removes only temporary rows and leaves the next permanent write at their origin.</summary>
    internal void Erase() => Paint([], Size);

    /// <summary>Skips unchanged rows even when a new layout created fresh segment instances.</summary>
    private static bool Equal(Segment[] previous, Segment[] current)
    {
        if (previous.Length != current.Length) return false;
        for (var i = 0; i < current.Length; i++)
            if (previous[i].Text != current[i].Text || !Equals(previous[i].Style, current[i].Style)
                || !Equals(previous[i].Link, current[i].Link)) return false;
        return true;
    }

    /// <summary>Writes a complete patch through one console write rather than separate cursor and text writes.</summary>
    private sealed class Frame(List<Segment> output) : IRenderable
    {
        /// <summary>Uses the available viewport without requesting extra cells.</summary>
        public Measurement Measure(RenderOptions options, int maxWidth) => new(0, maxWidth);

        /// <summary>Emits the already bounded rows and their own relative cursor movements.</summary>
        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth) => output;
    }
}
