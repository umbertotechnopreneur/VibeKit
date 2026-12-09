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

using System.Globalization;
using HelpMe.Models;
using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Shows the current process, its recent output and its live input inside the command dialog.</summary>
internal sealed class CommandExecutionPopup(IAnsiConsole console, ILocalizationService text,
    TerminalOverlayPainter overlay, string command)
{
    private const int MaxLines = 96;
    private const int MaxLineCharacters = 4096;
    private const int StreamLabelWidth = 8;
    private readonly LinkedList<CommandOutputUpdate> _lines = new();
    private readonly LinkedListNode<CommandOutputUpdate>?[] _pending = new LinkedListNode<CommandOutputUpdate>?[2];

    /// <summary>Overwrites partial lines and moves their latest update into the visible tail.</summary>
    internal void Write(CommandOutputUpdate update)
    {
        var stream = update.IsError ? 1 : 0;
        var bounded = update with { Spans = RetainTail(update.Spans) };
        var node = _pending[stream];
        if (node is null) node = _lines.AddLast(bounded);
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

        var oldest = _lines.First!;
        var oldestStream = oldest.Value.IsError ? 1 : 0;
        if (_pending[oldestStream] == oldest) _pending[oldestStream] = null;
        _lines.RemoveFirst();
    }

    /// <summary>Repaints the output while keeping the timer, controls and reply in fixed positions.</summary>
    internal void Paint(TimeSpan elapsed, TimeSpan idle, CommandRunState state, ChatInputBuffer? draft,
        bool inputClosed, string? inputNotice = null, CommandExecutionResult? result = null)
    {
        var width = overlay.ContentWidth;
        var height = overlay.ContentHeight;
        var title = text.Text(result is null ? "Command.Running" : "Command.Output");
        var status = Status(elapsed, idle, state, result);
        if (height < 5 || width < 25)
        {
            overlay.Paint(status, title);
            return;
        }

        var options = new RenderOptions(console.Profile.Capabilities, new Size(width, height)) { Height = height };
        var footer = Footer(draft, inputClosed, inputNotice, result, options, width, height);
        var rows = new List<IRenderable>
        {
            new FullscreenLine(TerminalText.Safe(command).Replace('\n', ' '), Style.Parse($"bold {TerminalTheme.Accent}")),
            status
        };
        if (height >= footer.Count + 6) rows.Add(new ThemeSeparator(width: width));

        var outputRows = Math.Max(0, height - rows.Count - footer.Count);
        var output = VisibleOutput(options, width, outputRows);
        rows.AddRange(output);
        rows.AddRange(Enumerable.Repeat<IRenderable>(Text.Empty, outputRows - output.Count));
        rows.AddRange(footer);
        overlay.Paint(new Rows(rows), title);
    }

    /// <summary>Reports observed process state and elapsed time using the same wording as the inline console.</summary>
    private IRenderable Status(TimeSpan elapsed, TimeSpan idle, CommandRunState state, CommandExecutionResult? result)
    {
        if (result is not null)
        {
            var outcome = result.Cancelled ? text.Text("Command.Interrupted")
                : result.TimedOut ? text.Text("Command.Timeout")
                : result.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? text.Text("Command.Timeout");
            var activity = state switch
            {
                CommandRunState.Completed => TerminalActivityState.Completed,
                CommandRunState.Interrupted => TerminalActivityState.Cancelled,
                _ => TerminalActivityState.Failed
            };
            return new TerminalActivityRow(text.Text("Command.ExitCode") + " " + outcome, activity, elapsed);
        }

        if (state == CommandRunState.StopRequested)
            return new TerminalActivityRow(text.Text("Command.Stopping"), TerminalActivityState.Cancelled, elapsed);

        var duration = Clock(elapsed);
        var label = _lines.Count == 0 ? text.Text("Command.NoOutputYet", duration)
            : text.Text("Command.Quiet", duration, Clock(idle));
        return new FullscreenLine(label, Style.Parse($"bold {TerminalTheme.Info}"));
    }

    /// <summary>Reserves visible space for the reply and its keyboard controls independently of output volume.</summary>
    private IReadOnlyList<IRenderable> Footer(ChatInputBuffer? draft, bool inputClosed, string? notice,
        CommandExecutionResult? result, RenderOptions options, int width, int height)
    {
        if (result is not null) return [];

        var footer = new List<IRenderable>();
        if (draft is not null)
        {
            var prefix = options.Unicode ? "stdin › " : "stdin > ";
            var row = inputClosed ? new Text("stdin · EOF", Style.Parse(TerminalTheme.Muted))
                : (IRenderable)new Markup($"[bold {TerminalTheme.Info}]{prefix}[/]"
                    + MultilineChatPrompt.FormatLine(draft.Text.Replace('\n', options.Unicode ? '↵' : ' '),
                        draft.Cursor, width - TerminalText.Width(prefix)));
            footer.Add(row);
        }

        if (!string.IsNullOrEmpty(notice))
            footer.Add(new FullscreenLine(notice, Style.Parse(TerminalTheme.Warning)));

        var instructions = draft is null || inputClosed ? text.Text("Command.StopKey")
            : text.Text("Command.StdinPopupKeys");
        IRenderable hint = new Text(instructions, Style.Parse(TerminalTheme.Muted));
        var hintRows = Segment.SplitLines(hint.Render(options, width)).Select(line => new OutputRow(line));
        footer.AddRange(hintRows.Take(Math.Max(1, height - footer.Count - 3)));

        if (height >= footer.Count + 6) footer.Insert(0, new ThemeSeparator(width: width));
        return footer;
    }

    /// <summary>Wraps the most recent output and keeps each visible row identified by stream.</summary>
    private IReadOnlyList<IRenderable> VisibleOutput(RenderOptions options, int width, int availableRows)
    {
        var rows = new List<IRenderable>(availableRows);
        for (var node = _lines.Last; node is not null && rows.Count < availableRows; node = node.Previous)
        {
            var update = node.Value;
            var paragraph = new Paragraph();
            foreach (var span in update.Spans)
            {
                var color = TerminalCommandOutput.Foreground(span.Foreground, update.IsError);
                paragraph.Append(span.Text, Style.Parse(span.Bold ? $"bold {color}" : color));
            }

            var streamColor = update.IsError ? TerminalTheme.Warning : TerminalTheme.Info;
            var prefix = new Segment(update.IsError ? "STDERR  " : "STDOUT  ", Style.Parse($"bold {streamColor}"));
            var wrapped = Segment.SplitLines(((IRenderable)paragraph).Render(options, width - StreamLabelWidth)).ToArray();
            if (wrapped.Length == 0) rows.Add(new OutputRow([prefix]));
            for (var index = wrapped.Length - 1; index >= 0 && rows.Count < availableRows; index--)
                rows.Add(new OutputRow(wrapped[index].AsEnumerable().Prepend(prefix)));
        }

        rows.Reverse();
        return rows;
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

    /// <summary>Passes through the colors of a prewrapped output row.</summary>
    private sealed class OutputRow(IEnumerable<Segment> segments) : IRenderable
    {
        /// <summary>Fits this row within the available width.</summary>
        public Measurement Measure(RenderOptions options, int maxWidth) => new(0, maxWidth);

        /// <summary>Writes the original styled cells without interpreting them as terminal markup.</summary>
        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth) =>
            Segment.Truncate(segments.Where(segment => !segment.IsControlCode && !segment.IsLineBreak), maxWidth);
    }
}
