// SPDX-License-Identifier: MIT

using HelpMe.Application;
using HelpMe.Models;
using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;
using Decision = HelpMe.Views.CommandAuthorizationView.CommandDecision;

namespace HelpMe.Views;

/// <summary>Shows one command at a time. Browsing never authorizes a command or changes the session mode.</summary>
internal sealed class InlineCommandMenu(IAnsiConsole console, ILocalizationService text, InlineCommandView view)
{
    private readonly ConsoleRenderOptions _options = TerminalSession.For(console).Options;

    /// <summary>Returns the keyboard actions supported by this command without wrapping the shortcut line.</summary>
    internal IRenderable Keys(int width, bool copyOnly, bool draft, bool countdown = false, bool edit = true)
    {
        var keys = new List<(string Key, string Label, string Color)>();
        if (!copyOnly)
        {
            keys.Add(countdown ? (text.Text("Chat.Key.Enter"), "Command.Execute", TerminalTheme.Success)
                : ("M", "Command.Manual", TerminalTheme.Success));
            if (edit) keys.Add(("E", "Direct.ShortEdit", TerminalTheme.Info));
        }
        keys.Add(("C", "Command.ShortCopy", TerminalTheme.Info));
        if (draft && !copyOnly) keys.Add(("P", "Command.Draft", TerminalTheme.Info));
        keys.Add(("X", "Command.ShortCopyAndExit", TerminalTheme.AccentSecondary));
        if (!copyOnly) keys.Add(("?", view.Expanded ? "Common.Back" : "Command.Details", TerminalTheme.AccentSecondary));
        keys.Add(("Esc", "Command.Skip", TerminalTheme.Error));

        return Shortcuts(width, keys);
    }

    /// <summary>Reserves a cell for every key before adding labels in priority order.</summary>
    private IRenderable Shortcuts(int width, List<(string Key, string Label, string Color)> keys)
    {
        var labels = keys.Select(k => text.Text(k.Label)).ToArray();
        var room = width - keys.Sum(k => TerminalText.Width(k.Key)) - (keys.Count - 1);
        var gap = room >= labels.Sum(l => TerminalText.Width(l) + 1) + keys.Count - 1 ? "  " : " ";
        room -= (gap.Length - 1) * (keys.Count - 1);
        var row = new Paragraph();
        for (var i = 0; i < keys.Count; i++)
        {
            if (i > 0) row.Append(gap);
            row.Append(keys[i].Key, Style.Parse($"bold {keys[i].Color}"));
            var length = TerminalText.Width(labels[i]) + 1;
            if (length > room) continue;
            room -= length;
            row.Append(" " + labels[i], Style.Parse(TerminalTheme.Primary));
        }
        return row;
    }

    /// <summary>Offers recovery in the failed command's existing position, with no automatic retry.</summary>
    internal Decision Failure(InlineCommandOutput output, CommandExecutionResult result, bool draft, CancellationToken token)
    {
        using var state = new TerminalStateScope(console, text, TerminalActivityState.NeedsInput);
        using var paste = new TerminalPasteScope(console);
        var reader = new TerminalInputReader(console.Input, 1024, win32Encoding: OperatingSystem.IsWindows() && paste.Enabled);
        view.Reset();

        /// <summary>Keeps the exit code and actions visible when the output wraps.</summary>
        void Paint()
        {
            var keys = new List<(string Key, string Label, string Color)>
            {
                (text.Text("Chat.Key.Enter"), "Command.Analyze", TerminalTheme.Info),
                ("E", "Direct.ShortEdit", TerminalTheme.Info),
                ("R", "Command.TryAgain", TerminalTheme.Warning),
                ("C", "Command.ShortCopy", TerminalTheme.Info)
            };
            if (draft) keys.Add(("P", "Command.Draft", TerminalTheme.Info));
            keys.Add(("?", view.Expanded ? "Common.Back" : "Command.Details", TerminalTheme.AccentSecondary));
            keys.Add(("Esc", "Command.Skip", TerminalTheme.NegativeAction));
            var error = result.TimedOut ? text.Text("Command.Timeout") : text.Text("Command.ExitCode") + ": " + result.ExitCode;
            view.Paint(Title(null), output.Inspect(view.Width, view.Expanded, failed: true),
                [Shortcuts(view.Width, keys)], new Text(error, Style.Parse(TerminalTheme.Error)), followTail: true);
        }

        try
        {
            while (true)
            {
                Paint();
                if (reader.ReadWithResize(console, Paint, token).Key is not { } key) continue;
                if (key.Key == ConsoleKey.Escape) return Decision.Cancel;
                if (!view.Usable) continue;
                if (key.Key is ConsoleKey.PageUp or ConsoleKey.PageDown) { view.PageVisibleRows(key.Key); continue; }
                if (view.Navigate(key) || key.Modifiers != 0) continue;
                if (key.Key == ConsoleKey.Enter) return Decision.Analyze;
                if (key.Key == ConsoleKey.R) return Decision.Retry;
                var choice = Shortcut(key, false, draft);
                if (choice is Decision.Edit or Decision.Copy or Decision.Draft or Decision.Cancel) return choice.Value;
            }
        }
        catch (InteractiveFlowCanceledException) { return Decision.Cancel; }
    }

    /// <summary>Builds the current page and interpreter rows from the actual viewport width.</summary>
    internal IRenderable Header(CommandPage? page, CommandPresentation presentation)
    {
        var width = view.Width;
        var context = presentation.Context(width);
        if (page is not { Count: > 1 }) return context;
        var position = text.Text("Command.Position", page.Index + 1, page.Count);
        var unicode = console.Profile.Capabilities.Unicode;
        var label = TerminalText.Safe(page.Label).ReplaceLineEndings(" ");
        var icon = _options.NoEmoji || !unicode ? "" : TerminalTheme.IconPrefix(_options, presentation.PageIcon, ">");
        var available = Math.Max(1, width - TerminalText.Width(position) - 2);
        var name = TerminalText.Clip(icon + label, Math.Max(1, available - 4));
        var selected = (unicode ? "‹ " : "< ") + name + (unicode ? " ›" : " >");
        var pager = new Paragraph().Append(selected, Style.Parse($"bold {TerminalTheme.SelectionForeground} on {TerminalTheme.SelectionBackground}"))
            .Append(new string(' ', Math.Max(1, width - TerminalText.Width(selected) - TerminalText.Width(position))))
            .Append(position, Style.Parse(TerminalTheme.Primary));
        return new Rows(pager, context);
    }

    /// <summary>Labels the card using the active theme and terminal symbol preference.</summary>
    internal string Title(CommandPage? page) => TerminalTheme.IconPrefix(_options, "⚡", ">") +
        text.Text(page is { Count: > 1 } ? "Command.Picker" : "Command.InlineTitle");

    /// <summary>Translates explicit hotkeys only. Arrow keys change the page, never the approval.</summary>
    internal static Decision? Shortcut(ConsoleKeyInfo key, bool copyOnly, bool draft) => key switch
    {
        { Key: ConsoleKey.Escape } or { Key: ConsoleKey.C, Modifiers: ConsoleModifiers.Control } => Decision.Cancel,
        { Modifiers: not 0 } => null,
        { Key: ConsoleKey.C } => Decision.Copy,
        { Key: ConsoleKey.X } => Decision.CopyAndExit,
        { Key: ConsoleKey.Enter } when copyOnly => Decision.Copy,
        { Key: ConsoleKey.M or ConsoleKey.Enter } when !copyOnly => Decision.Manual,
        { Key: ConsoleKey.E } when !copyOnly => Decision.Edit,
        { Key: ConsoleKey.P } when !copyOnly && draft => Decision.Draft,
        _ => null
    };

    /// <summary>Shows the current selection or a stopped automatic command with the same action row.</summary>
    internal (Decision Action, int Index) Browse(int count, Func<int, CommandPresentation> getPresentation,
        Func<int, CommandPage?> getPage, bool copyOnly, bool draft, string? warning, CancellationToken cancellationToken, int initialIndex = 0)
    {
        using var state = new TerminalStateScope(console, text, TerminalActivityState.NeedsInput);
        using var paste = new TerminalPasteScope(console);
        var reader = new TerminalInputReader(console.Input, 1024, win32Encoding: OperatingSystem.IsWindows() && paste.Enabled);
        var index = initialIndex;
        var presentation = getPresentation(index);
        view.Reset();

        /// <summary>Rebuilds the current page at the latest cell dimensions.</summary>
        void Paint()
        {
            var page = getPage(index);
            var footer = new List<IRenderable>();
            if (warning is not null) footer.Add(new Text(warning, Style.Parse(TerminalTheme.Warning)));
            footer.Add(Keys(view.Width, copyOnly, draft));
            view.Paint(Title(page), presentation.Preview(view.Width, view.Expanded), footer, pinned: Header(page, presentation));
        }

        try
        {
            while (true)
            {
                Paint();
                if (reader.ReadWithResize(console, Paint, cancellationToken).Key is not { } key) continue;
                if (key.Key == ConsoleKey.Escape) return (Decision.Cancel, index);
                if (!view.Usable) continue;
                if ((!copyOnly || key.KeyChar != '?') && view.Navigate(key)) continue;
                if (count > 1 && key.Key is ConsoleKey.LeftArrow or ConsoleKey.RightArrow)
                {
                    index = TerminalActionBar.MoveFocus(key, index, count);
                    presentation = getPresentation(index);
                    view.Reset();
                    continue;
                }
                if (Shortcut(key, copyOnly, draft) is { } action) return (action, index);
            }
        }
        catch (InteractiveFlowCanceledException) { return (Decision.Cancel, index); }
    }

    /// <summary>Requires a separate positive selection for exactly the reviewed command, defaulting to No.</summary>
    internal Decision Confirm(CommandPresentation presentation, CommandPage? page, CancellationToken token, bool stopped)
    {
        var choices = new TerminalMenuChoice<Decision>[]
        {
            new(Decision.Cancel, text.Text("Command.ManualNo"), Tone: TerminalMenuTone.Negative),
            new(Decision.Execute, text.Text("Command.ManualYes"), Tone: TerminalMenuTone.Positive)
        };
        return view.Choose(Title(page), expanded => stopped
            ? new Rows(presentation.Preview(view.Width, expanded),
                new Text(text.Text(presentation.HasAiReview ? "Command.AutoStopped" : "Command.NoReview"), Style.Parse(TerminalTheme.Warning)))
            : presentation.Preview(view.Width, expanded), choices, Decision.Back,
            token, allowDisclosure: true, question: text.Text("Command.Once"), pinned: () => Header(page, presentation));
    }
}
