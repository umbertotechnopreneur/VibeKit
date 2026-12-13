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

using System.Globalization;
using HelpMe.Models;
using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Coalesces partial stream updates and retains a bounded, ordered local output window.</summary>
internal sealed class InlineCommandOutput(IAnsiConsole console, ILocalizationService text, InlineCommandView view,
    CommandPresentation presentation)
{
    private const int MaxLines = 256;
    private const int MaxLineCharacters = 4096;
    private const int PageSize = 4;
    private int _older;
    private bool _failed;
    private bool _dropped;
    private readonly LinkedList<CommandOutputUpdate> _lines = new();
    private readonly LinkedListNode<CommandOutputUpdate>?[] _pending = new LinkedListNode<CommandOutputUpdate>?[2];

    /// <summary>Overwrites partial lines and moves their latest update into the visible tail.</summary>
    internal void Write(CommandOutputUpdate update)
    {
        var stream = update.IsError ? 1 : 0;
        var spans = RetainTail(update.Spans);
        if (!ReferenceEquals(spans, update.Spans)) _dropped = true;
        var bounded = update with { Spans = spans };
        var node = _pending[stream];
        if (node is null)
        {
            node = _lines.AddLast(bounded);
            if (_older > 0) _older++;
        }
        else
        {
            node.Value = bounded;
            if (node != _lines.Last)
            {
                _lines.Remove(node);
                _lines.AddLast(node);
            }
        }
        _pending[stream] = update.CompleteLine ? null : node;

        if (_lines.Count <= MaxLines) return;
        _dropped = true;
        _older = Math.Min(_older, MaxLines - PageSize);

        var oldest = _lines.First!;
        var oldestStream = oldest.Value.IsError ? 1 : 0;
        if (_pending[oldestStream] == oldest) _pending[oldestStream] = null;
        _lines.RemoveFirst();
    }

    internal bool Writing { get; private set; }
    internal bool SuppliedInput { get; private set; }
    internal bool HasOutput => _lines.Count > 0;
    internal bool HasEarlier => _lines.Count > PageSize;

    /// <summary>Changes pages or opens the input field without passing keyboard shortcuts to the process.</summary>
    internal bool Handle(ConsoleKeyInfo key, bool canWrite)
    {
        if (Writing) return false;
        if (key.KeyChar == '?' || (view.Expanded && key.Key is ConsoleKey.PageUp or ConsoleKey.PageDown))
            return view.Navigate(key);
        if (key.Key is ConsoleKey.PageUp or ConsoleKey.PageDown)
        {
            if (view.PageVisibleRows(key.Key)) return true;
            _older = Math.Clamp(_older + (key.Key == ConsoleKey.PageUp ? PageSize : -PageSize), 0, Math.Max(0, _lines.Count - PageSize));
            return true;
        }
        if (!canWrite || key is not { Key: ConsoleKey.I, Modifiers: 0 }) return false;
        Writing = true;
        return true;
    }

    /// <summary>Displays the reply editor on a typed or pasted line without storing the reply in the transcript.</summary>
    internal void BeginReply() => Writing = true;

    /// <summary>Closes the inline editor when the channel accepts a reply.</summary>
    internal void EndReply(bool supplied)
    {
        Writing = false;
        SuppliedInput |= supplied;
    }

    /// <summary>Fits the last four logical updates, status, and draft into the current chat viewport.</summary>
    internal void Paint(TimeSpan elapsed, TimeSpan idle, CommandRunState state, ChatInputBuffer? draft,
        bool inputClosed, string? notice)
    {
        var width = view.Width;
        var rows = new List<IRenderable>();
        if (view.Expanded)
        {
            rows.Add(new Text(" "));
            rows.Add(presentation.Review(width, SuppliedInput));
        }
        var footer = new List<IRenderable>();
        if (_lines.Count == 0) rows.Add(new Text(text.Text("Command.Waiting"), Style.Parse(TerminalTheme.Muted)));
        else
        {
            rows.AddRange(OutputRows(width, false, view.Height >= 20));
            if (idle >= TimeSpan.FromSeconds(10))
                rows.Add(new Text(text.Text("Command.LastOutput", Clock(idle)), Style.Parse(TerminalTheme.Muted)));
        }

        if (state == CommandRunState.StopRequested)
            footer.Add(new Text(text.Text("Command.Stopping"), Style.Parse(TerminalTheme.Warning)));
        else
        {
            if (Writing && draft is not null)
            {
                var prompt = console.Profile.Capabilities.Unicode ? "stdin › " : "stdin > ";
                var line = MultilineChatPrompt.FormatLine(draft.Text.Replace('\n', '↵'), draft.Cursor, Math.Max(1, width - prompt.Length));
                footer.Add(new Markup($"[bold {TerminalTheme.Accent}]{prompt}[/]{line}"));
                if (view.Height >= 12) footer.Add(new Text(text.Text("Command.InputLocal"), Style.Parse(TerminalTheme.Muted)));
            }
            if (notice is not null)
                footer.Add(new Text(notice, Style.Parse(TerminalTheme.Warning)));
            else if (!Writing && (inputClosed || SuppliedInput))
                footer.Add(new Text(inputClosed ? "stdin · EOF" : text.Text("Command.SentLocal"), Style.Parse(TerminalTheme.Muted)));
            footer.Add(Keys(width, draft is not null && !inputClosed));
        }

        view.Paint(text.Text("Command.InProgress"), new Rows(rows), footer, view.Activity(elapsed),
            followTail: _older == 0, pinned: view.Height >= 15
                ? new Rows(presentation.Context(width), presentation.Summary(width)) : presentation.Summary(width));
    }

    /// <summary>Prioritizes interruption and complete shortcuts, then adds labels as cells become available.</summary>
    private IRenderable Keys(int width, bool canWrite)
    {
        var actions = new List<(string Key, string Label, string Color)>();
        if (Writing)
        {
            actions.Add((text.Text("Chat.Key.Enter"), text.Text("Command.SendLine"), TerminalTheme.Success));
            actions.Add(("Ctrl+D", text.Text("Command.InputEnd"), TerminalTheme.Info));
        }
        actions.Add(("Esc", text.Text("Command.Stop"), TerminalTheme.NegativeAction));
        if (!Writing)
        {
            if (canWrite) actions.Add(("I", "stdin", TerminalTheme.Info));
            actions.Add(("?", text.Text(view.Expanded ? "Common.Back" : "Command.Review"), TerminalTheme.Accent));
        }

        var labels = actions.Select(action => action.Key).ToArray();
        var cells = TerminalText.Width(string.Join(" · ", labels));
        foreach (var i in Enumerable.Range(0, actions.Count).OrderByDescending(index => actions[index].Key == "Esc"))
        {
            var length = TerminalText.Width(actions[i].Label) + 1;
            if (cells + length > width) continue;
            labels[i] += " " + actions[i].Label;
            cells += length;
        }
        return new TerminalShortcutHint(string.Join(" · ", labels), TerminalSession.For(console).Options, [],
            actions.Select(action => action.Color).ToArray(), width);
    }

    /// <summary>Returns the final compact page and exposes paging only for retained output.</summary>
    internal IEnumerable<IRenderable> Finish(int width, bool failed)
    {
        _older = 0;
        _failed = failed;
        if (_lines.Count == 0) yield break;
        foreach (var row in OutputRows(width, failed, view.Height >= 20)) yield return row;
    }

    /// <summary>Shows earlier output directly in the same editable region, keeping main scrollback unchanged.</summary>
    internal IRenderable Inspect(int width, bool review, bool failed = false)
    {
        var rows = new List<IRenderable> { presentation.Summary(width) };
        if (review) rows.Add(presentation.Review(width, SuppliedInput));
        else rows.AddRange(_lines.Select(update => StreamRow(update, failed || _failed)));
        return new Rows(rows);
    }

    /// <summary>Forgets potentially echoed input before releasing the output view to the prompt.</summary>
    internal void ForgetPrivateOutput()
    {
        if (!SuppliedInput) return;
        _lines.Clear();
        Array.Clear(_pending);
    }

    /// <summary>Preserves stream order and puts extra breathing room between logical lines on taller screens.</summary>
    private IEnumerable<IRenderable> OutputRows(int width, bool failed, bool spaced)
    {
        var first = Math.Max(0, _lines.Count - PageSize - _older);
        if (_dropped) yield return new Text(text.Text("Command.LogLimit"), Style.Parse(TerminalTheme.Warning));
        if (HasEarlier && !SuppliedInput)
        {
            var range = text.Text("Command.ReviewScroll", first + 1, first + PageSize, _lines.Count);
            var label = TerminalText.Width(range) <= width ? range : text.Text("Command.ReviewScrollKeys");
            yield return new Text(label, Style.Parse(TerminalTheme.Muted));
        }
        foreach (var update in _lines.Skip(first).Take(PageSize))
        {
            if (spaced) yield return new Text(" ");
            yield return StreamRow(update, failed);
        }
    }

    /// <summary>Keeps stream names aligned, even for wrapped child lines and wide characters.</summary>
    private static IRenderable StreamRow(CommandOutputUpdate update, bool failed)
    {
        var tone = !update.IsError ? TerminalTheme.Info : failed ? TerminalTheme.Error : TerminalTheme.Warning;
        var prefix = new Text(update.IsError ? "stderr" : "stdout", Style.Parse($"bold {tone}"));
        var paragraph = new Paragraph();
        foreach (var span in update.Spans)
        {
            var color = span.Foreground < 0 ? TerminalTheme.Primary : TerminalCommandOutput.Foreground(span.Foreground, update.IsError);
            paragraph.Append(span.Text, Style.Parse(span.Bold ? $"bold {color}" : color));
        }
        var grid = new Grid();
        grid.AddColumn(new GridColumn { Width = 6, Padding = new Padding(0, 0, 2, 0) });
        grid.AddColumn(new GridColumn { Padding = new Padding(0) });
        grid.AddRow(prefix, paragraph);
        return grid;
    }

    /// <summary>Bounds exceptionally long logical rows while keeping their latest readable text and colors.</summary>
    private static IReadOnlyList<CommandOutputSpan> RetainTail(IReadOnlyList<CommandOutputSpan> spans)
    {
        if (spans.Sum(span => span.Text.Length) <= MaxLineCharacters) return spans;

        var retained = new List<CommandOutputSpan>();
        var remaining = MaxLineCharacters - 1;
        for (var index = spans.Count - 1; index >= 0 && remaining > 0; index--)
        {
            var span = spans[index];
            var start = Math.Max(0, span.Text.Length - remaining);
            if (start > 0 && char.IsLowSurrogate(span.Text[start])) start++;
            retained.Add(span with { Text = span.Text[start..] });
            remaining -= Math.Min(remaining, span.Text.Length);
        }
        retained.Add(new("…", -1, false));
        retained.Reverse();
        return retained;
    }

    /// <summary>Formats elapsed and silent durations as a stable clock without fractions.</summary>
    private static string Clock(TimeSpan duration) =>
        TimeSpan.FromTicks(duration.Ticks - duration.Ticks % TimeSpan.TicksPerSecond).ToString("c", CultureInfo.InvariantCulture);
}
