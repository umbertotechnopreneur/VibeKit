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
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT - see LICENSE
 *
 * VBWR E */

using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Edits a command inside its existing review dialog and leaves submission to the review workflow.</summary>
internal sealed class CommandPopupEditor(IAnsiConsole console, ILocalizationService text, TerminalOverlayPainter overlay)
{
    /// <summary>Collects a typed or pasted command, returning null when the draft is discarded or empty.</summary>
    internal string? Edit(string command, int limit, CancellationToken cancellationToken)
    {
        var buffer = new ChatInputBuffer(limit);
        if (!buffer.Insert(command))
            throw new ArgumentException("The initial command exceeds the editor limit.", nameof(command));

        using var paste = new TerminalPasteScope(console);
        var keyboard = new TerminalInputReader(console.Input, limit, win32Encoding: OperatingSystem.IsWindows() && paste.Enabled);
        string? error = null;
        void Paint() => PaintEditor(buffer, limit, error);

        try
        {
            while (true)
            {
                Paint();
                var input = ReadEvent(keyboard, Paint, cancellationToken);
                if (input.Key is { Key: ConsoleKey.Escape }) return null;
                if (!FullscreenViewport.CanUse(console)) continue;

                error = null;
                if (input.PasteTooLong || input.Paste is { } value && !buffer.Insert(value))
                {
                    error = text.Text("Chat.InputTooLong", limit);
                }
                else if (input.Key is { } key)
                {
                    if (key is { Key: ConsoleKey.Enter, Modifiers: 0 })
                        return string.IsNullOrWhiteSpace(buffer.Text) ? null : buffer.Text;
                    if (key is { Key: ConsoleKey.U, Modifiers: ConsoleModifiers.Control })
                        buffer = new ChatInputBuffer(limit);
                    else if (!buffer.Edit(key))
                        error = text.Text("Chat.InputTooLong", limit);
                }
            }
        }
        catch (InteractiveFlowCanceledException)
        {
            return null;
        }
    }

    /// <summary>Fits the logical lines and caret above a fixed editing footer.</summary>
    private void PaintEditor(ChatInputBuffer buffer, int limit, string? error)
    {
        var title = text.Text("Command.Edit");
        if (!FullscreenViewport.CanUse(console))
        {
            overlay.Paint(new Text(text.Text("Form.TooSmall"), Style.Parse(TerminalTheme.Warning)), title);
            return;
        }

        var width = overlay.ContentWidth;
        var height = overlay.ContentHeight;
        var lines = buffer.Text.Split('\n');
        var active = buffer.Text.AsSpan(0, buffer.Cursor).Count('\n');
        var lineStart = buffer.Cursor == 0 ? 0 : buffer.Text.LastIndexOf('\n', buffer.Cursor - 1) + 1;
        var nearLimit = (long)buffer.Text.Length * 5 >= (long)limit * 4;
        var status = error ?? (nearLimit
            ? text.Text("Chat.InputCount", buffer.Text.Length, limit, limit - buffer.Text.Length)
            : lines.Length > 1 ? text.Text("Command.EditPopupLine", active + 1, lines.Length) : null);
        IRenderable hint = new Text(text.Text("Command.EditPopupKeys"), Style.Parse(TerminalTheme.Muted));
        var options = new RenderOptions(console.Profile.Capabilities, new Size(width, height)) { Height = height };
        var hintRows = Segment.SplitLines(hint.Render(options, width)).Count();
        var inputRows = Math.Max(1, height - hintRows - (status is null ? 1 : 2));
        var first = Math.Clamp(active - inputRows / 2, 0, Math.Max(0, lines.Length - inputRows));
        var rows = new List<IRenderable>(height);

        for (var offset = 0; offset < inputRows; offset++)
        {
            var index = first + offset;
            if (index >= lines.Length)
            {
                rows.Add(new Text(" "));
                continue;
            }

            var marker = index == active ? console.Profile.Capabilities.Unicode ? "› " : "> " : "  ";
            int? caret = index == active ? buffer.Cursor - lineStart : null;
            var line = MultilineChatPrompt.FormatLine(lines[index], caret, Math.Max(1, width - 2));
            rows.Add(new Markup($"[{TerminalTheme.Accent}]{marker}[/]{line}"));
        }

        if (status is not null)
        {
            var tone = error is not null ? TerminalTheme.Error : nearLimit ? TerminalTheme.Warning : TerminalTheme.Muted;
            rows.Add(new FullscreenLine(status, Style.Parse(tone)));
        }

        rows.Add(new ThemeSeparator(width: width));
        rows.Add(hint);
        overlay.Paint(new Rows(rows), title);
    }

    /// <summary>Repaints on resize without consuming or starting a second pending key read.</summary>
    private TerminalInputEvent ReadEvent(TerminalInputReader keyboard, Action repaint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pending = keyboard.ReadAsync(cancellationToken);
        var size = (console.Profile.Width, console.Profile.Height);
        while (!pending.IsCompleted)
        {
            Task.WhenAny(pending, Task.Delay(100, cancellationToken)).GetAwaiter().GetResult();
            cancellationToken.ThrowIfCancellationRequested();
            var current = (console.Profile.Width, console.Profile.Height);
            if (current == size) continue;

            size = current;
            repaint();
        }

        return pending.GetAwaiter().GetResult();
    }
}
