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

using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Edits a command in the active conversation and leaves submission to the review workflow.</summary>
internal sealed class InlineCommandEditor(IAnsiConsole console, ILocalizationService text, InlineCommandView view)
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
                var input = keyboard.ReadWithResize(console, Paint, cancellationToken);
                if (input.Key is { Key: ConsoleKey.Escape }) return null;
                if (!view.Usable) continue;

                error = null;
                if (input.Paste is { } pasteText && HelpMe.Models.CommandInput.HasUnsafeControls(pasteText))
                    error = text.Text("Command.BadPaste");
                else if (input.PasteTooLong || input.Paste is { } value && !buffer.Insert(value))
                {
                    error = text.Text("Chat.InputTooLong", limit);
                }
                else if (input.Key is { } key)
                {
                    if (key is { Key: ConsoleKey.Enter, Modifiers: 0 })
                    {
                        if (HelpMe.Models.CommandInput.HasUnsafeControls(buffer.Text))
                        {
                            error = text.Text("Command.BadPaste");
                            continue;
                        }
                        return string.IsNullOrWhiteSpace(buffer.Text) ? null : buffer.Text;
                    }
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
        if (!view.Usable)
        {
            view.Paint(title, new Text(" "), []);
            return;
        }

        var width = view.Width;
        var height = view.Height;
        var lines = buffer.Text.Split('\n');
        var active = buffer.Text.AsSpan(0, buffer.Cursor).Count('\n');
        var lineStart = buffer.Cursor == 0 ? 0 : buffer.Text.LastIndexOf('\n', buffer.Cursor - 1) + 1;
        var nearLimit = (long)buffer.Text.Length * 5 >= (long)limit * 4;
        var status = error ?? (nearLimit
            ? text.Text("Chat.InputCount", buffer.Text.Length, limit, limit - buffer.Text.Length)
            : lines.Length > 1 ? text.Text("Command.EditorLine", active + 1, lines.Length) : null);
        IRenderable hint = new Text(text.Text("Command.EditorKeys"), Style.Parse(TerminalTheme.Muted));
        var options = new RenderOptions(console.Profile.Capabilities, new Size(width, height)) { Height = height };
        var hintRows = Segment.SplitLines(hint.Render(options, width)).Count();
        var inputRows = Math.Max(1, height - hintRows - (status is null ? 3 : 4));
        var first = Math.Clamp(active - inputRows / 2, 0, Math.Max(0, lines.Length - inputRows));
        var rows = new List<IRenderable>(height);

        for (var offset = 0; offset < inputRows; offset++)
        {
            var index = first + offset;
            if (index >= lines.Length) break;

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

        view.Paint(title, new Rows(rows), [hint]);
    }

}
