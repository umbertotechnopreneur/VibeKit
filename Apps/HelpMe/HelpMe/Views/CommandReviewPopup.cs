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
 * Human guidance: Show command review over the originating chat.
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT - see LICENSE
 *
 * VBWR E */

using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;
using CommandDecision = HelpMe.Views.CommandAuthorizationView.CommandDecision;

namespace HelpMe.Views;

/// <summary>Displays command review above the active chat without changing the terminal's scrollback.</summary>
internal sealed class CommandReviewPopup(IAnsiConsole console, ILocalizationService text) : IDisposable
{
    private const int BackdropFooterRows = 5;
    private readonly TerminalSession _session = TerminalSession.For(console);
    private TerminalOverlayPainter? _overlay;
    private IDisposable? _viewport;

    /// <summary>Edits the pending command inside the current review surface.</summary>
    internal string? Edit(string command, int limit, CancellationToken cancellationToken) =>
        new CommandPopupEditor(console, text, OpenOverlay()).Edit(command, limit, cancellationToken);

    /// <summary>Shows the running command in the same dialog and alternate buffer used for review.</summary>
    internal CommandExecutionPopup CreateExecutionView(string command) =>
        new(console, text, OpenOverlay(), command);

    /// <summary>Keeps the revised command and chat visible while the workflow checks it again.</summary>
    internal void ShowRevision(string command) => OpenOverlay().Paint(new Rows(
        new Text(text.Text("Command.ReviewingRevision"), Style.Parse($"bold {TerminalTheme.Info}")),
        new Text(" "),
        new Text(TerminalText.VisibleControls(command.ReplaceLineEndings("\n")), Style.Parse(TerminalTheme.Primary))),
        text.Text("Command.Preview"));

    /// <summary>Restores the original chat buffer before returning or executing the command.</summary>
    public void Dispose() => _viewport?.Dispose();

    /// <summary>Opens the viewport once for preview, editing and fresh review.</summary>
    private TerminalOverlayPainter OpenOverlay()
    {
        _viewport ??= FullscreenViewport.Open(console);
        return _overlay ??= CreateOverlay();
    }

    /// <summary>Waits for a deliberate choice while keeping the full preview scrollable.</summary>
    internal T Choose<T>(string title, IRenderable details, IReadOnlyList<TerminalMenuChoice<T>> choices,
        T cancelled, CancellationToken cancellationToken)
    {
        var overlay = OpenOverlay();
        var preview = new Preview(details);
        using var paste = new TerminalPasteScope(console);
        var reader = new TerminalInputReader(console.Input, 1024, win32Encoding: OperatingSystem.IsWindows() && paste.Enabled);
        var input = new FullscreenInput(console, text, reader);
        var selected = 0;

        void Paint()
        {
            if (!FullscreenViewport.CanUse(console))
            {
                overlay.Paint(new Text(text.Text("Form.TooSmall"), Style.Parse(TerminalTheme.Warning)), title);
                return;
            }

            var split = overlay.ContentWidth >= 76 && overlay.ContentHeight >= 12;
            var visible = Math.Min(choices.Count, split ? overlay.ContentHeight - 3 : overlay.ContentHeight >= 12 ? 2 : 1);
            var first = Math.Clamp(selected - visible / 2, 0, choices.Count - visible);
            var choicesToPaint = new List<IRenderable>();
            for (var index = first; index < first + visible; index++)
            {
                var choice = choices[index];
                var focused = index == selected;
                var style = focused ? $"bold {TerminalTheme.SelectionForeground} on {TerminalTheme.SelectionBackground}"
                    : TerminalChoiceMenu.Color(choice.Tone);
                var marker = focused ? console.Profile.Capabilities.Unicode ? "› " : "> " : "  ";
                choicesToPaint.Add(new FullscreenLine(marker + choice.Label, Style.Parse(style)));
            }
            var navigation = new Text(text.Text("Terminal.ChoiceKeys", selected + 1, choices.Count), Style.Parse(TerminalTheme.Muted));
            if (split)
                PaintWideReview(overlay, preview, title, choicesToPaint, navigation);
            else
                PaintReview(overlay, preview, title, [.. choicesToPaint, navigation]);
        }

        try
        {
            Paint();
            while (input.ReadKey(Paint, cancellationToken: cancellationToken) is { } key)
            {
                if (key.Key == ConsoleKey.Escape) return cancelled;
                if (!FullscreenViewport.CanUse(console)) continue;
                if (key is { Key: ConsoleKey.Enter, Modifiers: 0 })
                {
                    return choices[selected].Value;
                }

                selected = key.Key switch
                {
                    ConsoleKey.UpArrow => (selected + choices.Count - 1) % choices.Count,
                    ConsoleKey.DownArrow => (selected + 1) % choices.Count,
                    ConsoleKey.Home => 0,
                    ConsoleKey.End => choices.Count - 1,
                    _ => selected
                };
                preview.Scroll(key.Key);
                Paint();
            }
        }
        catch (InteractiveFlowCanceledException) { }
        return cancelled;
    }

    /// <summary>Uses a split preview and action list when both can remain readable at once.</summary>
    private void PaintWideReview(TerminalOverlayPainter overlay, Preview preview, string title,
        IReadOnlyList<IRenderable> actions, IRenderable navigation)
    {
        var width = overlay.ContentWidth;
        var height = overlay.ContentHeight;
        var actionsWidth = Math.Min(34, width / 3);
        var bodyWidth = width - actionsWidth - 3;
        var options = new RenderOptions(console.Profile.Capabilities, new Size(width, height)) { Height = height };
        var bodyRows = height - 3;
        var body = preview.VisibleRows(options, bodyWidth, bodyRows);
        var rows = new List<IRenderable>(height);
        var color = Style.Parse(TerminalTheme.Divider);
        for (var index = 0; index < bodyRows; index++)
        {
            var left = body[index].Render(options, bodyWidth).ToArray();
            IEnumerable<Segment> action = index < actions.Count ? actions[index].Render(options, actionsWidth) : [];
            var separator = new Segment(new string(' ', Math.Max(0, bodyWidth - left.Sum(segment => segment.CellCount())))
                + (console.Profile.Capabilities.Unicode ? " │ " : " | "), color);
            rows.Add(new SegmentRow(left.Append(separator).Concat(action)));
        }
        rows.Add(preview.PageHint(text, width));
        rows.Add(new ThemeSeparator(width: width));
        rows.Add(navigation);
        overlay.Paint(new Rows(rows), title);
    }

    /// <summary>Shows the live direct-mode countdown next to the preview in the same modal.</summary>
    internal CommandDecision CountDown(string title, IRenderable details, bool allowEdit, CancellationToken cancellationToken)
    {
        var result = CommandDecision.Cancel;
        var overlay = OpenOverlay();
        var preview = new Preview(details);
        var countdown = new CommandCountdownView(console, text);
        var previous = (Seconds: -1, Width: 0, Height: 0, Offset: -1);

        bool Paint(TimeSpan remaining)
        {
            if (!FullscreenViewport.CanUse(console)) return false;
            var current = (Seconds: (int)Math.Ceiling(remaining.TotalSeconds), console.Profile.Width,
                console.Profile.Height, preview.Offset);
            if (current != previous)
            {
                previous = current;
                PaintReview(overlay, preview, title, countdown.PopupRows(remaining, allowEdit));
            }
            return true;
        }

        try
        {
            result = countdown.WaitForDecisionAsync(cancellationToken, allowEdit, Paint, preview.Scroll,
                    () => FullscreenViewport.CanUse(console))
                .GetAwaiter().GetResult();
        }
        catch (InteractiveFlowCanceledException) { }
        return result;
    }

    /// <summary>Fits the review between a fixed action footer and the visible scroll indicator.</summary>
    private void PaintReview(TerminalOverlayPainter overlay, Preview preview, string title, IReadOnlyList<IRenderable> actions)
    {
        var width = overlay.ContentWidth;
        var height = overlay.ContentHeight;
        var options = new RenderOptions(console.Profile.Capabilities, new Size(width, height)) { Height = height };
        IRenderable footerContent = new Rows(new IRenderable[] { new ThemeSeparator(width: width) }.Concat(actions));
        var footer = Segment.SplitLines(footerContent.Render(options, width)).Select(line => new SegmentRow(line)).ToArray();
        var bodyRows = Math.Max(1, height - footer.Length - 1);
        var body = preview.VisibleRows(options, width, bodyRows);
        var rows = new List<IRenderable>(body);
        rows.Add(preview.PageHint(text, width));
        rows.AddRange(footer);
        overlay.Paint(new Rows(rows), title);
    }

    /// <summary>Leaves the chat heading and the most recent lines outside the modal's edges.</summary>
    private TerminalOverlayPainter CreateOverlay() =>
        new(console, CreateBackdrop, maxWidth: 104, maxHeight: 23,
            topInset: frame => frame.Height >= 26 ? 5 : 3,
            bottomInset: frame => frame.Height >= 26 ? BackdropFooterRows : 4, widthPercent: 84);

    /// <summary>Reuses the active chat's retained original turns and status in the inactive workspace.</summary>
    private IRenderable CreateBackdrop(FullscreenFrame frame)
    {
        var width = Math.Max(1, Math.Min(ConversationText.MaximumWidth, frame.Width - 3));
        var options = new RenderOptions(console.Profile.Capabilities, new Size(width, frame.Height));
        var status = new TerminalPromptBar(text, _session.LastStatus, session: _session)
            .Footer(width, console.Profile.Capabilities.Unicode);
        var bodyHeight = Math.Max(0, frame.Height - FullscreenHeader.Height - status.Count - 3);
        var recent = new List<IRenderable>();

        foreach (var turn in _session.History.Turns.Reverse())
        {
            if (recent.Count >= bodyHeight) break;
            var label = turn.Speaker ?? text.Text("Terminal.Role." + turn.Kind);
            var color = turn.Kind == TerminalTurnKind.Assistant ? TerminalTheme.Accent : TerminalTheme.Primary;
            var children = new List<IRenderable> { new ThemeSeparator(label.Replace('\n', ' '), color, width) };
            if (turn.Title.Length > 0 && !string.Equals(turn.Title, label, StringComparison.Ordinal))
                children.Add(new Text(turn.Title, Style.Parse($"bold {TerminalTheme.Primary}")));
            children.Add(turn.Content);

            IRenderable turnContent = new Rows(children);
            var lines = Segment.SplitLines(turnContent.Render(options, width));
            var visible = lines.TakeLast(bodyHeight - recent.Count).Select(line => new SegmentRow(line));
            recent.InsertRange(0, visible);
        }

        var body = Enumerable.Repeat<IRenderable>(new Text(" "), bodyHeight - recent.Count).Concat(recent);
        var rows = new List<IRenderable>
        {
            FullscreenHeader.Create(text.Text("Chat.Title"), _session.Options),
            new Padder(new Rows(body), new Padding(2, 0, 0, 0)),
            new ThemeSeparator()
        };
        rows.AddRange(status.Select(row => new Padder(new Markup(row), new Padding(2, 0, 0, 0))));
        return new FormSurface(new Rows(rows));
    }

    /// <summary>Retains wrapped preview segments while allowing the user to page through long commands and reviews.</summary>
    private sealed class Preview(IRenderable details)
    {
        private int _width;
        private int _pageSize;
        private SegmentLine[] _lines = [];

        internal int Offset { get; private set; }

        /// <summary>Moves the preview independently of the selected action.</summary>
        internal void Scroll(ConsoleKey key) => Offset = key switch
        {
            ConsoleKey.PageUp => Math.Max(0, Offset - _pageSize),
            ConsoleKey.PageDown => Math.Min(Math.Max(0, _lines.Length - _pageSize), Offset + _pageSize),
            _ => Offset
        };

        /// <summary>Uses all visible preview space and preserves styled fragments when the viewport changes.</summary>
        internal IReadOnlyList<IRenderable> VisibleRows(RenderOptions options, int width, int pageSize)
        {
            if (width != _width)
            {
                _width = width;
                _lines = Segment.SplitLines(details.Render(options, width)).ToArray();
            }
            _pageSize = pageSize;
            Offset = Math.Clamp(Offset, 0, Math.Max(0, _lines.Length - pageSize));
            return Enumerable.Range(0, pageSize).Select(index => Offset + index < _lines.Length
                ? (IRenderable)new SegmentRow(_lines[Offset + index]) : new Text(" ")).ToArray();
        }

        /// <summary>Indicates when part of the preview is outside the current page.</summary>
        internal IRenderable PageHint(ILocalizationService text, int width) => _lines.Length <= _pageSize
            ? new Text(" ")
            : new FullscreenLine(text.Text("Command.ReviewScroll", Offset + 1, Math.Min(Offset + _pageSize, _lines.Length), _lines.Length),
                Style.Parse(TerminalTheme.Muted));
    }

    /// <summary>Reuses one wrapped row of an existing renderable without parsing its text as markup.</summary>
    private sealed class SegmentRow(IEnumerable<Segment> segments) : IRenderable
    {
        /// <summary>Fits the row into its parent's allotted width.</summary>
        public Measurement Measure(RenderOptions options, int maxWidth) => new(0, maxWidth);

        /// <summary>Emits only visible text cells from the original row.</summary>
        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth) =>
            Segment.Truncate(segments.Where(segment => !segment.IsControlCode && !segment.IsLineBreak), maxWidth);
    }
}
