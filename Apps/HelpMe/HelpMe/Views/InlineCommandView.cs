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
using CommandDecision = HelpMe.Views.CommandAuthorizationView.CommandDecision;

namespace HelpMe.Views;

/// <summary>Shares a single scrolling-chat position across assessment, approval, editing and execution.</summary>
internal sealed class InlineCommandView(IAnsiConsole console, ILocalizationService text, bool atPrompt = false) : IDisposable
{
    private readonly InlineTerminalRegion _region = new(console);
    private readonly TerminalActivityClock _clock = new();
    private readonly TerminalSession _session = TerminalSession.For(console);
    private int _offset;
    private int _pageSize;
    private bool _started;
    private bool _scrollable;
    private bool _expanded;
    private bool _readingPage;
    private int _maxOffset;

    private int ParentWidth => !atPrompt && _session.TurnBorder is not null ? 2 : 0;
    internal int Width => Math.Max(1, ConversationText.Column(console).Width - ParentWidth);
    internal int Height => Math.Max(1, console.Profile.Height - 1);
    internal bool Usable => Width >= 24 && Height >= 7;
    internal bool Expanded => _expanded;

    /// <summary>Displays the same clock used during model inference.</summary>
    internal IRenderable Activity(TimeSpan elapsed) => _clock.Append(new Paragraph(), elapsed,
        console.Profile.Capabilities.Unicode, !_session.Options.NoAnimation);

    /// <summary>Preserves the speaker's rail while the command owns the next rows.</summary>
    private void Start()
    {
        if (_started) return;
        if (!atPrompt)
        {
            console.Cursor.Hide();
        }
        _started = true;
    }

    /// <summary>Releases transient terminal rows even after cancellation or an execution failure.</summary>
    public void Dispose()
    {
        if (!_started) return;
        _started = false;
        try { _region.Erase(); }
        finally { if (!atPrompt) console.Cursor.Show(); }
    }

    /// <summary>Shows a cancellable risk check inline, without entering another screen.</summary>
    internal async Task WaitForReviewAsync(string command,
        Func<CancellationToken, Task> assess, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var state = new TerminalStateScope(console, text, TerminalActivityState.Working);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var commandText = new Text(TerminalText.VisibleControls(command.ReplaceLineEndings("\n")),
            Style.Parse($"bold {TerminalTheme.Info}"));
        var cancelHint = new Text("Esc " + text.Text("Common.Cancel"), Style.Parse(TerminalTheme.NegativeAction));
        void Refresh() => Paint(text.Text("Command.Reviewing"), commandText, [cancelHint], Activity(started.Elapsed));
        Refresh();
        var pending = assess(request.Token);
        try
        {
            while (!pending.IsCompleted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                while (console.Input.IsKeyAvailable())
                {
                    var key = console.Input is EscapeAwareConsoleInput wrapped
                        ? await wrapped.ReadRawKeyAsync(true, cancellationToken).ConfigureAwait(false)
                        : await console.Input.ReadKeyAsync(true, cancellationToken).ConfigureAwait(false);
                    if (key is not null && key.Value.Key != ConsoleKey.Escape) continue;

                    await request.CancelAsync().ConfigureAwait(false);
                    try { await pending.ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new InteractiveFlowCanceledException();
                }

                var tick = Task.Delay(TimeSpan.FromMilliseconds(125), cancellationToken);
                if (await Task.WhenAny(pending, tick).ConfigureAwait(false) == pending) break;

                cancellationToken.ThrowIfCancellationRequested();
                Refresh();
            }

            await pending.ConfigureAwait(false);
        }
        finally
        {
            if (!pending.IsCompleted) await request.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Opens or closes the local disclosure without executing, changing focus or creating a second preview.</summary>
    internal bool Navigate(ConsoleKeyInfo key)
    {
        if (key.KeyChar == '?')
        {
            _expanded = !_expanded;
            _readingPage = false;
            _offset = 0;
            return true;
        }

        if (key.Key is not (ConsoleKey.PageUp or ConsoleKey.PageDown)) return false;
        _offset = Math.Max(0, _offset + (key.Key == ConsoleKey.PageUp ? -_pageSize : _pageSize));
        return true;
    }

    /// <summary>Lets a wrapped output page move by physical rows before advancing to other events.</summary>
    internal bool PageVisibleRows(ConsoleKey key)
    {
        if (!_scrollable || key == ConsoleKey.PageUp && _offset == 0 || key == ConsoleKey.PageDown && _offset == _maxOffset)
            return false;
        _offset = Math.Clamp(_offset + (key == ConsoleKey.PageUp ? -_pageSize : _pageSize), 0, _maxOffset);
        _readingPage = _offset != _maxOffset;
        return true;
    }

    /// <summary>Resets review navigation when the displayed command or stage changes.</summary>
    internal void Reset()
    {
        _offset = 0;
        _expanded = false;
        _scrollable = false;
        _readingPage = false;
    }

    /// <summary>Shows a paged inline review with manual confirmation defaulting to cancel.</summary>
    internal T Choose<T>(string title, Func<bool, IRenderable> content, IReadOnlyList<TerminalMenuChoice<T>> choices,
        T cancelled, CancellationToken cancellationToken, bool allowDisclosure = false,
        string? question = null, Func<IRenderable>? pinned = null)
    {
        using var paste = new TerminalPasteScope(console);
        var reader = new TerminalInputReader(console.Input, 1024, win32Encoding: OperatingSystem.IsWindows() && paste.Enabled);
        var selected = 0;
        Reset();

        void Refresh()
        {
            var footer = new List<IRenderable>();
            if (question is not null) footer.Add(new Text(question, Style.Parse(TerminalTheme.Primary)));
            if (choices.Count > 1)
                footer.Add(TerminalActionBar.Create(choices, selected, preferredIndent: question is null ? 0 : 4));
            else
                footer.Add(new Text(text.Text("Command.ReviewBack", choices[0].Label), Style.Parse(TerminalTheme.Muted)));
            if (question is not null && Height >= 10)
            {
                var hint = text.Text("Command.ManualKeys");
                if (!console.Profile.Capabilities.Unicode) hint = hint.Replace("←/→", "</>", StringComparison.Ordinal);
                var disclosure = "? " + text.Text(_expanded ? "Common.Back" : "Command.Details");
                if (TerminalText.Width(hint + " · " + disclosure) <= Width) hint += " · " + disclosure;
                else if (TerminalText.Width(hint) > Width) hint = disclosure + " · Esc";
                if (TerminalText.Width(hint) <= Width) footer.Add(new Text(hint, Style.Parse(TerminalTheme.Muted)));
            }
            Paint(title, content(_expanded), footer, pinned: pinned?.Invoke());
        }

        try
        {
            while (true)
            {
                Refresh();
                var input = reader.ReadWithResize(console, Refresh, cancellationToken);
                if (input.Key is not { } key) continue;
                if (key.Key == ConsoleKey.Escape) return cancelled;
                if (!Usable) continue;
                if (key.KeyChar == '?' && !allowDisclosure) return choices[^1].Value;
                if (Navigate(key)) continue;
                if (key is { Key: ConsoleKey.Enter, Modifiers: 0 }) return choices[selected].Value;
                selected = TerminalActionBar.MoveFocus(key, selected, choices.Count);
            }
        }
        catch (InteractiveFlowCanceledException) { return cancelled; }
    }

    /// <summary>Reopens the last review or output page in place of an empty prompt, using its existing keyboard reader.</summary>
    internal void Inspect(InlineCommandOutput result, TerminalInputReader reader, bool review)
    {
        void Refresh() => Paint(text.Text(review ? "Command.Review" : "Command.Output"),
            result.Inspect(Width, review),
            [new Text(text.Text("Command.ReviewBack", text.Text("Common.Back")), Style.Parse(TerminalTheme.Muted))]);
        try
        {
            while (true)
            {
                Refresh();
                if (reader.ReadWithResize(console, Refresh).Key is not { } key) continue;
                if (key.Key is ConsoleKey.Escape or ConsoleKey.Enter || key.KeyChar == '?') return;
                Navigate(key);
            }
        }
        catch (InteractiveFlowCanceledException) { }
    }

    /// <summary>Suspends auto-execution while reading details or paging a long preview.</summary>
    internal async Task<CommandDecision> CountDownAsync(Func<bool, IRenderable> content, bool allowEdit, CancellationToken cancellationToken,
        bool canStage, Func<IRenderable> context)
    {
        Reset();
        var countdown = new CommandCountdownView(console, text);
        var menu = new InlineCommandMenu(console, text, this);
        (int Seconds, int Width, int Height, int Offset, bool Expanded, bool Scrollable)? previous = null;

        bool Refresh(TimeSpan remaining)
        {
            var seconds = Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds));
            var size = _region.Size;
            var current = (seconds, size.Width, size.Height, _offset, _expanded, _scrollable);
            if (current != previous || !_region.Current)
            {
                var status = _expanded || _scrollable ? text.Text("Command.ReviewPaused") : text.Text("Direct.Countdown", seconds);
                Paint(text.Text("Command.Preview"), content(_expanded),
                    [menu.Keys(Width, false, canStage, countdown: true, edit: allowEdit)], new Text(status, Style.Parse(TerminalTheme.Warning)),
                    pinned: context());
                previous = current;
            }
            return Usable && _region.Current;
        }

        try
        {
            return await countdown.WaitForDecisionAsync(cancellationToken, allowEdit, Refresh, Navigate,
                () => _expanded || _scrollable || !_region.Current, canStage: canStage).ConfigureAwait(false);
        }
        catch (InteractiveFlowCanceledException) { return CommandDecision.Cancel; }
    }

    /// <summary>Renders a bounded body above the editor and shortcuts, using the current cell width and height.</summary>
    internal void Paint(string title, IRenderable body, IReadOnlyList<IRenderable> footer, IRenderable? right = null,
        bool followTail = false, IRenderable? pinned = null)
    {
        Start();
        var size = _region.Size;
        var width = Math.Max(1, Math.Min(ConversationText.MaximumWidth, size.Width - 1) - 2 - ParentWidth);
        var height = Math.Max(1, size.Height - 1);
        var options = new RenderOptions(console.Profile.Capabilities, new Size(width, height)) { Height = height };
        if (width < 24 || height < 7)
        {
            _region.Paint([[new Segment(TerminalText.Clip(text.Text("Form.TooSmall"), size.Width - 1),
                Style.Parse(TerminalTheme.Warning))]], size);
            return;
        }

        var color = TerminalTurnHeader.Color(TerminalTurnKind.Tool);
        var edge = Style.Parse(color);
        var rail = new Segment(options.Unicode ? "│ " : "| ", edge);
        var heading = new List<Segment> { new(options.Unicode ? "╭─" : "+-", edge) };
        var end = right?.Render(options, width).Where(cell => !cell.IsControlCode && !cell.IsLineBreak).ToArray() ?? [];
        var endWidth = end.Sum(cell => cell.CellCount());
        if (endWidth > width - 5)
        {
            end = [];
            endWidth = 0;
        }
        var ruleWidth = width - endWidth;
        heading.AddRange(((IRenderable)new ThemeSeparator(title, color, ruleWidth, true)).Render(options, ruleWidth));
        heading.AddRange(end);
        var frame = new List<Segment[]> { heading.ToArray() };
        var bottom = ParentWidth > 0 && height >= 10 ? _session.TurnBorder?.Bottom(console) : null;
        if (bottom is not null) height--;
        var actions = footer.SelectMany((item, group) => InlineTerminalRegion.Lines(item, options, width)
                .Select(row => (Group: group, Cells: row)))
            .TakeLast(Math.Max(1, height - 5)).ToArray();
        var lines = InlineTerminalRegion.Lines(body, options, width).ToArray();
        var gaps = new List<int>(7);
        var available = Math.Max(1, height - actions.Length - 3);
        if (pinned is not null)
        {
            var summary = InlineTerminalRegion.Lines(pinned, options, width).Take(available).ToArray();
            if (summary.Length <= available - 2)
            {
                foreach (var row in summary) frame.Add([rail, .. row]);
                available -= summary.Length;
                if (summary.Length > 0 && lines.Length > 0 && lines[0].Any(cell => !string.IsNullOrWhiteSpace(cell.Text)))
                    gaps.Add(frame.Count);
            }
            else lines = [.. InlineTerminalRegion.Lines(pinned, options, width), .. lines];
        }
        _scrollable = lines.Length > available;
        _pageSize = Math.Max(1, available - (_scrollable ? 1 : 0));
        _maxOffset = Math.Max(0, lines.Length - _pageSize);
        _offset = Math.Clamp(_offset, 0, _maxOffset);
        if (followTail && !_expanded && !_readingPage) _offset = _maxOffset;

        foreach (var row in lines.Skip(_offset).Take(_pageSize)) frame.Add([rail, .. row]);
        if (_scrollable)
        {
            var hint = text.Text("Command.ReviewScroll", _offset + 1, Math.Min(_offset + _pageSize, lines.Length), lines.Length);
            frame.Add([rail, new Segment(TerminalText.Clip(hint, width), Style.Parse(TerminalTheme.Muted))]);
        }

        var divider = frame.Count;
        frame.Add([rail, .. ((IRenderable)new ThemeSeparator(width: width)).Render(options, width)]);
        for (var i = 0; i < actions.Length; i++)
        {
            if (i > 0 && actions[i].Group != actions[i - 1].Group) gaps.Add(frame.Count);
            frame.Add([rail, .. actions[i].Cells]);
        }

        // Spend only spare rows on spacing, keeping wrapped text and paging independent of padding.
        var spare = height - frame.Count - 1;
        if (spare > 0 && !_scrollable)
        {
            gaps.Add(divider);
            gaps.Add(divider + 1);
            gaps.Add(1);
            gaps.Add(frame.Count);
            foreach (var index in gaps.Distinct().Take(spare).OrderDescending())
                frame.Insert(index, [rail]);
        }
        var fade = Math.Max(0, ruleWidth - TerminalText.Width(title + " ")) / 2;
        frame.Add([new Segment(options.Unicode ? "╰" : "+", edge),
            .. ((IRenderable)new ThemeSeparator(null, color, fade, true)).Render(options, fade)]);
        if (ParentWidth > 0 && _session.TurnBorder is { } parent)
        {
            var outer = new Segment(options.Unicode ? "│ " : "| ", Style.Parse(parent.Color));
            for (var i = 0; i < frame.Count; i++) frame[i] = [outer, .. frame[i]];
            if (bottom is not null) frame.Add([.. ((IRenderable)new Markup(bottom)).Render(options, width)]);
        }
        _region.Paint(frame, size);
    }
}
