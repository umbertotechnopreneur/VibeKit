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
 * Copyright (c) 2026 Umberto Giacobbi. All rights reserved.
 * License: MIT - see LICENSE
 *
 * VBWR E */

using System.Globalization;
using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Reads wizard choices and fields while drawing their state inside the modal supplied by the caller.</summary>
internal sealed class FirstRunPopupInput(IAnsiConsole console, ILocalizationService text, ConsoleRenderOptions options)
{
    /// <summary>Returns the highlighted choice after an explicit confirmation.</summary>
    internal T Choose<T>(IRenderable details, IReadOnlyList<TerminalMenuChoice<T>> choices, Action<IRenderable> paint,
        CancellationToken ct) => Select(details, choices, paint, multiple: false, ct)[0];

    /// <summary>Returns only the choices the user explicitly checked before confirming.</summary>
    internal IReadOnlyList<T> ChooseMany<T>(IRenderable details, IReadOnlyList<TerminalMenuChoice<T>> choices,
        Action<IRenderable> paint, CancellationToken ct) => Select(details, choices, paint, multiple: true, ct);

    /// <summary>Edits a bounded single-line draft and passes secret contents only to the caller and validator.</summary>
    internal string ReadText(IRenderable details, string label, string currentValue, bool secret,
        Func<string, ValidationResult> validate, Action<IRenderable> paint, CancellationToken ct)
    {
        var limit = secret ? OpenAiKeyPolicy.MaximumLength : PreferredNamePolicy.MaximumLength;
        var buffer = new ChatInputBuffer(limit);
        var detailScroll = new DetailScroll();
        string? error = null;
        using var paste = new TerminalPasteScope(console);
        var keyboard = new TerminalInputReader(console.Input, limit, win32Encoding: OperatingSystem.IsWindows() && paste.Enabled);

        void Paint()
        {
            var draft = buffer.Text;
            var showDraft = !secret && validate(draft).Successful;
            var before = showDraft ? draft[..buffer.Cursor] : new string('•', buffer.Cursor);
            var after = showDraft ? draft[buffer.Cursor..] : new string('•', draft.Length - buffer.Cursor);
            var fallback = secret ? text.Text("Form.SecretInput") : currentValue;
            var field = new TerminalFormRow(new Text(label, Style.Parse(TerminalTheme.Primary)),
                width => EditLine(before, after, fallback, width));
            IRenderable[] fields = error is null ? [field] : [field, new FullscreenLine(error, Style.Parse(TerminalTheme.Error))];
            var hint = text.Text("Form.EditFooter").Replace(" | ", " · ", StringComparison.Ordinal);
            paint(new PopupBody(details, fields, 0, detailScroll, [Shortcut(hint)], fields.Length));
        }

        Paint();
        while (true)
        {
            var input = ReadEvent(keyboard, Paint, ct);
            if (input.Key is { Key: ConsoleKey.Escape }) throw new InteractiveFlowCanceledException();
            if (!CanInteract) continue;
            error = null;

            if (input.Key is { Key: ConsoleKey.Enter, Modifiers: 0 })
            {
                var value = buffer.Text.Length == 0 && !secret ? currentValue : buffer.Text;
                var result = validate(value);
                if (result.Successful) return value;
                error = secret ? text.Text("Oobe.InvalidKey") : result.Message ?? text.Text("Setup.PreferredNameInvalid");
            }
            else if (input.PasteTooLong)
            {
                error = text.Text("Form.InputTooLong", limit);
            }
            else if (input.Paste is { } pastedText)
            {
                var line = pastedText.ReplaceLineEndings(" ").Replace('\t', ' ');
                if (line.Any(char.IsControl))
                    error = text.Text(secret ? "Oobe.InvalidKey" : "Setup.PreferredNameInvalid");
                else if (!buffer.Insert(line))
                    error = text.Text("Form.InputTooLong", limit);
            }
            else if (input.Key is { } key && !detailScroll.Handle(key.Key))
            {
                if (key is { Key: ConsoleKey.U } && key.Modifiers.HasFlag(ConsoleModifiers.Control))
                    buffer = new ChatInputBuffer(limit);
                else if (key.Key is not (ConsoleKey.Tab or ConsoleKey.Enter) && !buffer.Edit(key))
                    error = text.Text("Form.InputTooLong", limit);
            }

            Paint();
        }
    }

    private bool CanInteract => console.Profile.Width >= 60 && console.Profile.Height >= 20;

    /// <summary>Runs the shared single-choice and checkbox navigation without publishing intermediate selections.</summary>
    private IReadOnlyList<T> Select<T>(IRenderable details, IReadOnlyList<TerminalMenuChoice<T>> choices,
        Action<IRenderable> paint, bool multiple, CancellationToken ct)
    {
        if (choices.Count == 0)
        {
            if (multiple) return [];
            throw new ArgumentException("A single-choice dialog needs at least one choice.", nameof(choices));
        }

        var cursor = 0;
        var detailScroll = new DetailScroll();
        var selected = new bool[choices.Count];
        var keyboard = new FullscreenInput(console, text);

        void Paint()
        {
            var rows = choices.Select((choice, index) =>
            {
                var focused = index == cursor;
                var marker = focused ? "› " : "  ";
                var check = multiple ? selected[index] ? "[x]  " : "[ ]  " : string.Empty;
                var style = focused ? $"bold {TerminalTheme.SelectionForeground} on {TerminalTheme.SelectionBackground}"
                    : TerminalChoiceMenu.Color(choice.Tone);
                return new FullscreenLine(marker + check + choice.Label, Style.Parse(style));
            }).ToArray();
            var hint = Shortcut(text.Text("Terminal.ChoiceKeys", cursor + 1, choices.Count));
            IRenderable[] actions = multiple
                ? [new FullscreenLine(text.Text("Home.CheckboxHelp"), Style.Parse(TerminalTheme.Muted)), hint]
                : [hint];
            paint(new PopupBody(details, rows, cursor, detailScroll, actions, Math.Min(3, rows.Length)));
        }

        Paint();
        while (true)
        {
            var key = keyboard.ReadKey(Paint, cancellationToken: ct, allowEndOfInput: true);
            if (key is null || key.Value.Key == ConsoleKey.Escape) throw new InteractiveFlowCanceledException();
            if (!CanInteract) continue;

            switch (key.Value.Key)
            {
                case ConsoleKey.Enter:
                    return multiple ? choices.Where((_, index) => selected[index]).Select(choice => choice.Value).ToArray()
                        : [choices[cursor].Value];
                case ConsoleKey.UpArrow:
                    cursor = (cursor + choices.Count - 1) % choices.Count;
                    break;
                case ConsoleKey.DownArrow:
                    cursor = (cursor + 1) % choices.Count;
                    break;
                case ConsoleKey.Home:
                    cursor = 0;
                    break;
                case ConsoleKey.End:
                    cursor = choices.Count - 1;
                    break;
                case ConsoleKey.Spacebar when multiple:
                    selected[cursor] = !selected[cursor];
                    break;
                default:
                    if (!detailScroll.Handle(key.Value.Key)) continue;
                    break;
            }

            Paint();
        }
    }

    /// <summary>Waits for a keyboard or paste event and repaints if a resize arrives first.</summary>
    private TerminalInputEvent ReadEvent(TerminalInputReader reader, Action repaint, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var pending = reader.ReadAsync(ct);
        var size = (console.Profile.Width, console.Profile.Height);
        while (!pending.IsCompleted)
        {
            Task.WhenAny(pending, Task.Delay(100, ct)).GetAwaiter().GetResult();
            ct.ThrowIfCancellationRequested();
            var current = (console.Profile.Width, console.Profile.Height);
            if (current == size) continue;
            size = current;
            repaint();
        }

        return pending.GetAwaiter().GetResult();
    }

    /// <summary>Builds a shared styled one-row hint that clips to the width assigned by the popup.</summary>
    private IRenderable Shortcut(string hint) => new TerminalShortcutHint(hint, options, [], [], int.MaxValue);

    /// <summary>Fits the visible draft around its caret and marks any omitted left edge without splitting graphemes.</summary>
    private static IRenderable EditLine(string before, string after, string fallback, int width)
    {
        var budget = Math.Max(0, width - 1);
        if (before.Length == 0 && after.Length == 0)
        {
            return new FullscreenLine("▏" + TerminalText.Clip(fallback, budget), Style.Parse(TerminalTheme.Muted));
        }

        var leftBudget = TerminalText.Width(after) > budget / 2 ? budget / 2 : budget - TerminalText.Width(after);
        var prefix = FitTail(before, leftBudget);
        var suffix = TerminalText.Clip(after, budget - TerminalText.Width(prefix));

        return new FullscreenLine(prefix + "▏" + suffix, Style.Parse($"bold {TerminalTheme.Info}"));
    }

    /// <summary>Fits the rightmost complete graphemes before the caret with an overflow marker.</summary>
    private static string FitTail(string value, int width)
    {
        if (width <= 0) return string.Empty;
        if (TerminalText.Width(value) <= width) return value;
        var elements = StringInfo.ParseCombiningCharacters(value);
        var start = value.Length;
        var remaining = width - 1;
        for (var index = elements.Length - 1; index >= 0; index--)
        {
            var position = elements[index];
            var cells = TerminalText.Width(value[position..start]);
            if (cells > remaining) break;
            remaining -= cells;
            start = position;
        }
        return "…" + value[start..];
    }

    /// <summary>Tracks scrolling bounds independently of the focused control.</summary>
    private sealed class DetailScroll
    {
        private int _offset;
        private int _limit;

        /// <summary>Pages supporting text without changing the current choice or draft.</summary>
        internal bool Handle(ConsoleKey key)
        {
            if (key == ConsoleKey.PageUp) _offset = Math.Max(0, _offset - 1);
            else if (key == ConsoleKey.PageDown) _offset = Math.Min(_limit, _offset + 1);
            else return false;
            return true;
        }

        /// <summary>Clamps the scroll position to the rows available after rendering or resizing.</summary>
        internal int Fit(int total, int visible)
        {
            _limit = Math.Max(0, total - visible);
            return _offset = Math.Min(_offset, _limit);
        }
    }

    /// <summary>Keeps the active controls and their keyboard actions visible while supporting text scrolls independently.</summary>
    private sealed class PopupBody(IRenderable details, IReadOnlyList<IRenderable> controls, int cursor, DetailScroll detailScroll,
        IReadOnlyList<IRenderable> actions, int minimumControls) : IRenderable
    {
        /// <summary>Uses the popup's assigned width rather than the width of a particular field.</summary>
        public Measurement Measure(RenderOptions options, int maxWidth) => new(Math.Min(1, maxWidth), maxWidth);

        /// <summary>Fits the current selection and action hints within the popup at its current size.</summary>
        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        {
            var height = options.Height ?? options.ConsoleSize.Height;
            var withDivider = height >= 6;
            var available = Math.Max(1, height - actions.Count - (withDivider ? 1 : 0));
            var detailLines = Segment.SplitLines(details.Render(options, maxWidth)).ToArray();
            if (detailLines.Length + controls.Count > available)
            {
                detailLines = detailLines.Where(line => line.Any(segment => !string.IsNullOrWhiteSpace(segment.Text))).ToArray();
            }

            var spare = available - detailLines.Length - controls.Count;
            var spaceBeforeControls = detailLines.Length > 0 && spare > 0 ? 1 : 0;
            var spaceBeforeActions = withDivider && spare > spaceBeforeControls ? 1 : 0;
            var spaceBeforeDetails = detailLines.Length > 0 && spare > spaceBeforeControls + spaceBeforeActions ? 1 : 0;
            available -= spaceBeforeDetails + spaceBeforeControls + spaceBeforeActions;

            var controlReserve = Math.Min(minimumControls, Math.Max(1, available - 1));
            var detailsCapacity = Math.Max(0, available - controlReserve);
            var describeOverflow = detailsCapacity > 1 && detailLines.Length > detailsCapacity;
            if (describeOverflow) detailsCapacity--;
            var shownDetails = Math.Min(detailLines.Length, detailsCapacity);
            var firstDetail = detailScroll.Fit(detailLines.Length, shownDetails);
            var rows = new List<IEnumerable<Segment>>();
            rows.AddRange(detailLines.Skip(firstDetail).Take(shownDetails));
            if (describeOverflow)
            {
                rows.Add(new FullscreenLine($"PgUp/PgDn · {firstDetail + 1}–{firstDetail + shownDetails}/{detailLines.Length}",
                    Style.Parse(TerminalTheme.Info)).Render(options, maxWidth));
            }

            var shownControls = Math.Min(controls.Count, available - rows.Count);
            var firstControl = Math.Clamp(cursor - shownControls / 2, 0, Math.Max(0, controls.Count - shownControls));
            if (spaceBeforeDetails > 0) rows.Insert(0, [new Segment(" ")]);
            if (spaceBeforeControls > 0) rows.Add([new Segment(" ")]);
            rows.AddRange(controls.Skip(firstControl).Take(shownControls).Select(row => row.Render(options, maxWidth)));
            if (spaceBeforeActions > 0) rows.Add([new Segment(" ")]);
            if (withDivider) rows.Add(new ThemeSeparator().Render(options, maxWidth));
            rows.AddRange(actions.Select(action => action.Render(options, maxWidth)));

            for (var index = 0; index < rows.Count; index++)
            {
                if (index > 0) yield return Segment.LineBreak;
                foreach (var segment in rows[index]) yield return segment;
            }
        }
    }
}
