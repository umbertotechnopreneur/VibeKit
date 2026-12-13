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


using System.Globalization;
using System.Text;
using HelpMe.Models;
using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Edits a small scrolling input area with paste boundaries and an explicit keyboard submission.</summary>
internal sealed class MultilineChatPrompt(IAnsiConsole console, ILocalizationService text)
{

    #region Fields

    private readonly InlineTerminalRegion _region = new(console);
    private IReadOnlyList<string> _header = [];
    private IReadOnlyList<string> _footer = [];
    private (int Width, int Height) _paintedSize;
    private bool _isHomeRequest;
    private string _label = string.Empty;
    private IReadOnlyList<string> _hints = [];
    private ShellRuntimeStatus? _status;
    private IDisposable? _dock;

    #endregion

    #region Methods

    /// <summary>Starts a local command edit with the same controls and limit in review and retry flows.</summary>
    internal string ReadCommand(string command, int limit) =>
        Read(text.Text(command.Length == 0 ? "Chat.PasteCommand" : "Command.Edit"), limit,
            TerminalSession.For(console).LastStatus, initialCommand: command);

    /// <summary>Collects bounded pasted or typed text, preserving line breaks until a separate Enter key submits it.</summary>
    /// <param name="label">The label displayed beside the active input line.</param>
    /// <param name="maximumCharacters">The maximum number of characters accepted in the draft.</param>
    /// <param name="status">The runtime status displayed above the input.</param>
    /// <param name="showHint">Whether to show the full editing guide.</param>
    /// <param name="isHomeRequest">Whether this is a standalone script or diagnostic request.</param>
    /// <param name="initialCommand">An exact command draft for local review, outside conversation history.</param>
    /// <param name="initialDraft">An editable chat message the user has chosen to stage.</param>
    /// <exception cref="ArgumentOutOfRangeException">The character limit is not positive.</exception>
    /// <exception cref="InvalidOperationException">The terminal does not support paste-aware input.</exception>
    internal string Read(string label, int maximumCharacters, ShellRuntimeStatus? status = null, bool showHint = true,
        bool isHomeRequest = false, string? initialCommand = null, string? initialDraft = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCharacters);
        using var pasteMode = new TerminalPasteScope(console);

        if (!pasteMode.Enabled)
        {
            throw new InvalidOperationException(text.Text("Chat.PasteUnavailable"));
        }

        var buffer = new ChatInputBuffer(maximumCharacters);
        if ((initialCommand ?? initialDraft) is { } seed && !buffer.Insert(seed))
            throw new ArgumentException("The initial draft exceeds the editor limit.",
                initialCommand is null ? nameof(initialDraft) : nameof(initialCommand));
        var reader = new TerminalInputReader(console.Input, maximumCharacters, win32Encoding: OperatingSystem.IsWindows());

        _isHomeRequest = isHomeRequest || initialCommand is not null;
        _label = label;
        _status = status;
        var session = TerminalSession.For(console);

        if (_isHomeRequest) TerminalTurnHeader.End(console);
        session.LastStatus = status;
        using var state = new TerminalStateScope(console, text, TerminalActivityState.Ready);
        _hints = EditHints(showHint, initialCommand is not null);
        _dock = Dock();
        console.Cursor.Hide();
        var keepUserTurn = false;

        try
        {
            string? error = null;

            while (true)
            {
                Paint(buffer, error, maximumCharacters);
                var input = reader.ReadWithResize(console, () => Paint(buffer, error, maximumCharacters), paintedSize: _paintedSize);

                error = null;

                if (input.Paste is { } pasteText && HelpMe.Models.CommandInput.HasUnsafeControls(pasteText))
                    error = text.Text("Command.BadPaste");
                else if (input.PasteTooLong || input.Paste is { } pasted && !buffer.Insert(pasted))
                {
                    error = text.Text("Chat.InputTooLong", maximumCharacters);
                }
                else if (input.Key is { } key)
                {
                    if (!_isHomeRequest && buffer.Text.Length == 0 && session.LastCommand is { } command
                        && (key.KeyChar == '?' || key is { Key: ConsoleKey.PageUp, Modifiers: 0 } && command.HasEarlier))
                    {
                        EraseDraft();
                        using var inspection = new InlineCommandView(console, text, atPrompt: true);
                        inspection.Inspect(command, reader, key.KeyChar == '?');
                        continue;
                    }

                    if (!_isHomeRequest && TerminalHistoryView.IsShortcut(key) && FullscreenViewport.CanUse(console))
                    {
                        EraseDraft();
                        _dock?.Dispose();
                        TerminalHistoryView.Show(console, text, key, reader);
                        console.Cursor.Hide();
                        _dock = Dock();
                        continue;
                    }

                    if (key.Key == ConsoleKey.Enter && key.Modifiers == 0)
                    {
                        if (string.IsNullOrWhiteSpace(buffer.Text))
                        {
                            if (!_isHomeRequest) continue;
                            EraseDraft();
                            _dock?.Dispose();
                            return string.Empty;
                        }

                        EraseDraft();
                        _dock?.Dispose();
                        if (initialCommand is not null) return buffer.Text;
                        session.LastCommand = null;
                        keepUserTurn = !_isHomeRequest && (buffer.Text.Equals("/run", StringComparison.OrdinalIgnoreCase)
                            || buffer.Text.StartsWith("/run ", StringComparison.OrdinalIgnoreCase)
                            || buffer.Text.Equals("/retry", StringComparison.OrdinalIgnoreCase));
                        TerminalTurnHeader.Write(console, text, TerminalTurnKind.User);
                        var message = keepUserTurn && buffer.Text.StartsWith("/run ", StringComparison.OrdinalIgnoreCase) ? "/run" : buffer.Text;
                        ConversationText.Write(console, new Text(TerminalText.VisibleControls(message), Style.Parse(TerminalTheme.Primary)));
                        if (!keepUserTurn) TerminalTurnHeader.End(console);
                        if (!_isHomeRequest) session.History.Add(TerminalTurnKind.User, text.Text("Terminal.Role.User"),
                            new Text(TerminalText.Safe(buffer.Text), Style.Parse(TerminalTheme.Primary)), buffer.Text.Length);

                        return buffer.Text;
                    }

                    if (!buffer.Edit(key))
                    {
                        error = text.Text("Chat.InputTooLong", maximumCharacters);
                    }
                }
            }
        }
        finally
        {
            EraseDraft();
            _dock?.Dispose();
            _dock = null;
            if (!keepUserTurn) TerminalTurnHeader.End(console);
            console.Cursor.Show();
            _label = string.Empty;
            _hints = [];
            _status = null;
        }
    }

    #endregion

    #region Implementation

    /// <summary>Highlights readable localized key names separately from their short action descriptions.</summary>
    private string KeyPrefix(string key) =>
        $"[bold {TerminalTheme.Info}]{Markup.Escape(text.Text("Chat.Key." + key))}[/] ";

    /// <summary>Orders edit shortcuts from the full explanation to the single submit key.</summary>
    private IReadOnlyList<string> EditHints(bool showHint, bool editingCommand)
    {
        object[] keys = [KeyPrefix("Enter"), KeyPrefix("Newline"), KeyPrefix("Arrows"), KeyPrefix("Escape")];
        var shortHint = editingCommand ? Markup.Escape(text.Text("Command.EditKeys")) : text.Text("Chat.InputShortHint", keys);
        var hintParts = shortHint.Split(" · ", StringSplitOptions.TrimEntries);
        var hints = new List<string>();
        if (showHint && !editingCommand) hints.Add(text.Text("Chat.MultilineHint", keys));
        hints.Add(shortHint);
        if (hintParts.Length > 2) hints.Add(hintParts[0] + " · " + hintParts[^1]);
        hints.Add(hintParts[0]);
        hints.Add(KeyPrefix("Enter").TrimEnd());
        return hints;
    }

    /// <summary>Shares one row between left navigation, centered edit hints and right-aligned shell status.</summary>
    private string ControlsLine(TerminalPromptBar bar, int width)
    {
        var hint = _hints.FirstOrDefault(candidate => TerminalText.Width(Markup.Remove(candidate)) <= width);
        if (hint is null) return string.Empty;

        var hintWidth = TerminalText.Width(Markup.Remove(hint));
        var center = (width - hintWidth) / 2;
        var navigation = NavigationHint(center - 2);
        if (!_isHomeRequest && TerminalSession.For(console).LastCommand is not null)
        {
            var review = $"[bold {TerminalTheme.Accent}]?[/] [{TerminalTheme.Muted}]{Markup.Escape(text.Text("Command.Review"))}[/]";
            var label = navigation is null ? review : navigation + " · " + review;
            if (TerminalText.Width(Markup.Remove(label)) <= center - 2) navigation = label;
            else if (TerminalText.Width(Markup.Remove(review)) <= center - 2) navigation = review;
        }
        var navigationWidth = navigation is null ? 0 : TerminalText.Width(Markup.Remove(navigation));
        var row = navigation + new string(' ', center - navigationWidth) + $"[{TerminalTheme.Muted}]{hint}[/]";
        var rightWidth = width - center - hintWidth;
        var right = hint == _hints[0] ? bar.ShellStatus(rightWidth - 2, console.Profile.Capabilities.Unicode) : null;
        return right is null ? row : row + new string(' ', rightWidth - TerminalText.Width(Markup.Remove(right))) + right;
    }

    /// <summary>Positions standalone prompts while keeping an open turn contiguous with its input.</summary>
    private IDisposable? Dock() => TerminalSession.For(console).TurnBorder is null
        ? TerminalPromptDock.PlaceTemporarily(console, reservedRows: ReservedRows())
        : null;

    /// <summary>Redraws only owned input rows and fits the same draft to the resized viewport.</summary>
    /// <param name="buffer">The editable draft and its caret.</param>
    /// <param name="error">An optional input error.</param>
    /// <param name="maximumCharacters">The draft's character limit.</param>
    private void Paint(ChatInputBuffer buffer, string? error, int maximumCharacters)
    {
        var size = (console.Profile.Width, console.Profile.Height);

        var session = TerminalSession.For(console);
        var indent = PromptIndent(session);
        var width = Math.Max(1, size.Width - 1 - indent);
        if (_paintedSize != size)
        {
            var bar = new TerminalPromptBar(text, _status,
                showBorders: size.Height >= 8, showStatus: size.Height >= 4, session: session);
            _header = bar.Header(width);
            var controls = ControlsLine(bar, width);
            _footer = controls.Length == 0 ? [] : [controls];
            if (bar.GoalLine(width) is { } goal) _footer = [.. _footer, goal];
        }

        var lines = buffer.Text.Split('\n');
        var nearLimit = (long)buffer.Text.Length * 5 >= (long)maximumCharacters * 4;
        var visibleRows = Math.Max(1, size.Height - 1);
        var showStatus = visibleRows > 1 && (lines.Length > 1 || nearLimit || error is not null);
        var bottom = session.TurnBorder?.Bottom(console);
        var available = visibleRows - 1 - (showStatus ? 1 : 0);
        var footerRows = Math.Min(_footer.Count, available);
        available -= footerRows;
        if (available == 0) bottom = null;
        if (bottom is not null) available--;
        var headerRows = Math.Min(_header.Count, available);
        var inputRows = Math.Min(lines.Length, Math.Min(6, available - headerRows + 1));
        var current = buffer.Text.AsSpan(0, buffer.Cursor).Count('\n');
        var lineStart = buffer.Cursor == 0 ? 0 : buffer.Text.LastIndexOf('\n', buffer.Cursor - 1) + 1;
        var first = Math.Clamp(current - inputRows / 2, 0, Math.Max(0, lines.Length - inputRows));
        var rows = new List<string>(_header.Count + inputRows + _footer.Count + 1);
        rows.AddRange(_header.Take(headerRows));

        for (var offset = 0; offset < inputRows; offset++)
        {
            var index = first + offset;
            var active = index == current;
            var prompt = active && index == 0 ? _label : active ? "›" : string.Empty;
            var prefix = active ? "[bold " + TerminalTheme.Accent + "]" + Markup.Escape(prompt) + "[/] " : "  ";
            var line = index < lines.Length ? lines[index] : string.Empty;
            var prefixWidth = active ? new Segment(prompt + " ").CellCount() : 2;
            var markup = prefix + FormatLine(line, active ? buffer.Cursor - lineStart : null, Math.Max(1, width - prefixWidth));

            rows.Add(width > prefixWidth ? markup : FormatLine(line, null, width));
        }

        rows.AddRange(_footer.Take(footerRows));
        if (showStatus)
        {
            var status = error ?? (nearLimit
                ? text.Text("Chat.InputCount", buffer.Text.Length, maximumCharacters, maximumCharacters - buffer.Text.Length)
                : text.Text("Chat.InputLine", current + 1, lines.Length));
            var statusColor = error is not null ? TerminalTheme.Error : nearLimit ? TerminalTheme.Warning : TerminalTheme.Muted;

            rows.Add($"[{statusColor}]{Markup.Escape(Clip(status, width))}[/]");
        }

        var gutter = session.TurnBorder?.Gutter(indent, console.Profile.Capabilities.Unicode) ?? new string(' ', indent);
        for (var index = 0; index < rows.Count; index++) rows[index] = gutter + rows[index];
        if (bottom is not null) rows.Add(bottom);
        var options = new RenderOptions(console.Profile.Capabilities, new Size(size.Width, size.Height));
        _region.Paint(rows.Select(row => ((IRenderable)new Markup(row)).Render(options, Math.Max(1, size.Width - 1)).ToArray()), size);
        _paintedSize = size;
    }

    /// <summary>Reserves exactly the responsive strip, initial input row and optional bottom divider.</summary>
    private int ReservedRows()
    {
        var height = console.Profile.Height;
        var session = TerminalSession.For(console);
        var bar = new TerminalPromptBar(text, _status, height >= 8, height >= 4, session);
        var width = Math.Max(1, console.Profile.Width - 1 - PromptIndent(session));

        return bar.Header(width).Count + 1
            + (ControlsLine(bar, width).Length == 0 ? 0 : 1)
            + (bar.GoalLine(width) is null ? 0 : 1);
    }

    /// <summary>Keeps the caret and footer inside the available width, including at narrow sizes.</summary>
    private int PromptIndent(TerminalSession session) =>
        Math.Min(session.TurnBorder is null ? session.ChatIndent : 2, Math.Max(0, console.Profile.Width - 2));

    /// <summary>Shows the retained turn position and discovery keys only when the viewer is usable.</summary>
    private string? NavigationHint(int width)
    {
        var history = TerminalSession.For(console).History;

        if (width <= 0 || _isHomeRequest || history.Turns.Count == 0 || !FullscreenViewport.CanUse(console)) return null;

        var index = history.SelectedIndex ?? history.Turns.Count - 1;
        var position = text.Text("Terminal.TurnPosition", history.Turns[index].Number, history.Turns[^1].Number);
        var label = position + " · " + text.Text("Terminal.NavigationKeys");
        if (TerminalText.Width(label) > width) label = position;
        return TerminalText.Width(label) > width ? null : $"[{TerminalTheme.Muted}]{Markup.Escape(label)}[/]";
    }

    /// <summary>Removes the active draft while leaving committed turns in scrollback.</summary>
    private void EraseDraft()
    {
        _region.Erase();
        _paintedSize = default;
    }

    /// <summary>Clips a logical line around its caret without splitting Unicode characters or writing terminal controls.</summary>
    internal static string FormatLine(string line, int? caret, int width)
    {
        var starts = StringInfo.ParseCombiningCharacters(line);
        var elements = starts.Select((start, index) => TerminalText.VisibleControls(line[start..(index + 1 < starts.Length ? starts[index + 1] : line.Length)])).ToList();
        var cursor = caret.HasValue ? Array.FindIndex(starts, start => start >= caret.Value) : -1;

        if (caret == line.Length)
        {
            cursor = elements.Count;
            elements.Add(" ");
        }

        var first = 0;
        var beforeCursor = cursor < 0 ? 0 : elements.Take(cursor).Sum(CellWidth);

        var caretWidth = cursor >= 0 ? CellWidth(elements[cursor]) : 0;
        var roomBeforeCaret = width - caretWidth - (cursor < elements.Count - 1 ? 1 : 0);
        while (first < cursor && beforeCursor > Math.Max(0, roomBeforeCaret - (first > 0 && width > 1 ? 1 : 0)))
        {
            beforeCursor -= CellWidth(elements[first++]);
        }

        var result = new StringBuilder().Append($"[{TerminalTheme.Primary}]");
        var used = 0;

        if (first > 0 && width > 1)
        {
            result.Append($"[{TerminalTheme.Muted}]…[/]");
            used++;
        }

        for (var index = first; index < elements.Count; index++)
        {
            var element = elements[index];
            var cells = CellWidth(element);

            if (used + cells > width - (index + 1 < elements.Count ? 1 : 0))
            {
                if (used < width)
                {
                    result.Append($"[{TerminalTheme.Muted}]…[/]");
                }

                break;
            }

            if (index == cursor)
                result.Append($"[{TerminalTheme.SelectionForeground} on {TerminalTheme.SelectionBackground}]{Markup.Escape(element)}[/]");
            else
                result.Append(Markup.Escape(element));
            used += cells;
        }

        return result.Append("[/]").ToString();
    }

    /// <summary>Measures printable text in terminal cells for safe input-area redraws.</summary>
    private static int CellWidth(string value) => new Segment(value).CellCount();

    /// <summary>Clips status text to a single row without breaking Unicode text elements.</summary>
    private static string Clip(string value, int width)
    {
        var result = new StringBuilder();
        var enumerator = StringInfo.GetTextElementEnumerator(TerminalText.VisibleControls(value));
        var used = 0;

        while (enumerator.MoveNext())
        {
            var element = enumerator.GetTextElement();

            used += CellWidth(element);

            if (used > width)
            {
                break;
            }

            result.Append(element);
        }

        return result.ToString();
    }

    #endregion
}
