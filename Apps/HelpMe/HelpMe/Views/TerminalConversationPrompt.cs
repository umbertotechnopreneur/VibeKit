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


using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Shares inline decision menus with a docked session strip and the conversation's history shortcuts.</summary>
internal static class TerminalConversationPrompt
{

    #region Methods

    /// <summary>Returns an explicit menu choice while retaining selection when details or previous turns are inspected.</summary>
    /// <param name="console">The console used to display and read the menu.</param>
    /// <param name="text">The localized menu text.</param>
    /// <param name="choices">The available menu choices.</param>
    /// <param name="title">The heading displayed above the choices.</param>
    /// <param name="numbered">Whether number keys select choices immediately.</param>
    /// <param name="echoSelection">Whether the selected label remains in the conversation.</param>
    /// <exception cref="ArgumentException">Thrown when no choices are provided.</exception>
    internal static T Select<T>(IAnsiConsole console, ILocalizationService text,
        IReadOnlyList<TerminalMenuChoice<T>> choices, string title, bool numbered = false, bool echoSelection = true)
    {
        if (choices.Count == 0) throw new ArgumentException("A conversation menu needs choices.", nameof(choices));

        if (!console.Profile.Capabilities.Interactive || !console.Profile.Capabilities.Ansi
            || !console.Profile.Out.IsTerminal || Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            return TerminalChoiceMenu.Select(console, choices, title);
        }

        return SelectInteractive(console, text, choices, title, numbered, echoSelection);
    }

    /// <summary>Reads an inline decision without holding a live renderer while input is pending.</summary>
    /// <param name="console">The console used to display and read the menu.</param>
    /// <param name="text">The localized menu text.</param>
    /// <param name="choices">The available menu choices.</param>
    /// <param name="title">The heading displayed above the choices.</param>
    /// <param name="numbered">Whether number keys select choices immediately.</param>
    /// <param name="echoSelection">Whether the selected label remains in the conversation.</param>
    /// <exception cref="InteractiveFlowCanceledException">Thrown when the user cancels the menu.</exception>
    internal static T SelectInteractive<T>(IAnsiConsole console, ILocalizationService text,
        IReadOnlyList<TerminalMenuChoice<T>> choices, string title, bool numbered = false, bool echoSelection = true)
    {
        using var state = new TerminalStateScope(console, text, TerminalActivityState.NeedsInput);
        using var paste = new TerminalPasteScope(console);
        var reader = new TerminalInputReader(console.Input, 1024, win32Encoding: OperatingSystem.IsWindows());
        var input = new FullscreenInput(console, text, reader);
        var session = TerminalSession.For(console);
        var selected = 0;

        IReadOnlyList<IRenderable> Render()
        {
            var width = Math.Max(1, console.Profile.Width - 1 - session.ChatIndent);
            var rows = new List<IRenderable>();
            var choiceKeys = text.Text("Terminal.ChoiceKeys", selected + 1, choices.Count);
            string? separateNavigationKeys = null;
            if (FullscreenViewport.CanUse(console) && session.History.Turns.Count > 0)
            {
                var navigationKeys = text.Text("Terminal.NavigationKeys");
                var combinedKeys = choiceKeys + " · " + navigationKeys;
                if (TerminalText.Width(combinedKeys) <= width)
                    choiceKeys = combinedKeys;
                else
                    separateNavigationKeys = navigationKeys;
            }

            var hintStyle = Style.Parse(TerminalTheme.Muted);
            var footer = new List<IRenderable> { new Text(TerminalText.Clip(choiceKeys, width), hintStyle) };
            if (separateNavigationKeys is not null)
                footer.Add(new Text(TerminalText.Clip(separateNavigationKeys, width), hintStyle));
            if (session.LastStatus is { } status && console.Profile.Height >= 14)
            {
                var bar = new TerminalPromptBar(text, status, session: session);
                footer.AddRange(bar.Footer(width, console.Profile.Capabilities.Unicode).Select(row => new Markup(row)));
            }

            if (console.Profile.Height >= 10)
            {
                rows.Add(new ThemeSeparator(width: width));
            }

            rows.Add(new Markup($"[bold {TerminalTheme.Primary}]{Markup.Escape(TerminalText.Clip(title, width))}[/]"));
            rows.Add(new Text(" "));
            var visible = Math.Clamp((console.Profile.Height - rows.Count - footer.Count - 1) / 2,
                1, Math.Min(7, choices.Count));
            var first = Math.Clamp(selected - visible / 2, 0, choices.Count - visible);

            for (var index = first; index < first + visible; index++)
            {
                if (index > first) rows.Add(new Text(" "));

                var choice = choices[index];
                var label = (numbered ? $"{index}  " : string.Empty) + choice.Label;

                if (!string.IsNullOrWhiteSpace(choice.Detail)) label += " · " + choice.Detail;

                var style = index == selected
                    ? $"{TerminalTheme.SelectionForeground} on {TerminalTheme.SelectionBackground}"
                    : TerminalChoiceMenu.Color(choice.Tone);

                rows.Add(new Markup($"[{style}]{Markup.Escape(TerminalText.Clip((index == selected ? (console.Profile.Capabilities.Unicode ? "› " : "> ") : "  ") + label, width))}[/]"));
            }

            rows.Add(new Text(" "));
            rows.AddRange(footer);
            return rows;
        }

        IDisposable PlaceMenu() => TerminalPromptDock.PlaceTemporarily(console, reservedRows: Render().Count + 1);

        var dock = PlaceMenu();
        var paintedRows = 0;
        var paintedSize = (Width: console.Profile.Width, Height: console.Profile.Height);

        void EraseMenu()
        {
            if (paintedRows == 0) return;

            if (paintedSize != (console.Profile.Width, console.Profile.Height))
            {
                console.WriteLine();
                paintedRows = 0;

                return;
            }

            console.WriteAnsi(writer =>
            {
                writer.CursorUp(paintedRows);
                writer.Write("\r");

                for (var row = 0; row < paintedRows; row++)
                {
                    writer.EraseInLine(2);

                    if (row + 1 < paintedRows) writer.CursorDown(1);
                }

                if (paintedRows > 1) writer.CursorUp(paintedRows - 1);
            });
            paintedRows = 0;
        }

        void PaintMenu()
        {
            EraseMenu();
            paintedSize = (console.Profile.Width, console.Profile.Height);
            var menu = new Padder(new Rows(Render()), new Padding(session.ChatIndent, 0, 0, 0));
            var options = new RenderOptions(console.Profile.Capabilities, new Size(paintedSize.Width, paintedSize.Height));

            // Count physical output lines, including renderer-added spacing, rather than logical menu items.
            paintedRows = ((IRenderable)menu).Render(options, paintedSize.Width)
                .Sum(segment => segment.Text.Count(character => character == '\n')) + 1;
            console.Write(menu);
            console.WriteLine();
        }

        console.Cursor.Hide();

        try
        {
            PaintMenu();

            while (true)
            {
                var pressed = input.ReadKey(PaintMenu);

                if (pressed is not { } key) continue;

                if (TerminalHistoryView.IsShortcut(key))
                {
                    EraseMenu();
                    dock.Dispose();
                    TerminalHistoryView.Show(console, text, key, reader);
                    dock = PlaceMenu();
                    PaintMenu();
                    continue;
                }

                if (key.Key == ConsoleKey.Escape) throw new InteractiveFlowCanceledException();

                if (numbered && choices.Count <= 10 && key.Modifiers == 0
                    && key.KeyChar is >= '0' and <= '9' && key.KeyChar - '0' < choices.Count)
                {
                    selected = key.KeyChar - '0';
                    break;
                }

                if (key.Key == ConsoleKey.Enter && key.Modifiers == 0) break;

                var nextSelected = key.Key switch
                {
                    ConsoleKey.UpArrow => (selected + choices.Count - 1) % choices.Count,
                    ConsoleKey.DownArrow => (selected + 1) % choices.Count,
                    ConsoleKey.Tab => (selected + (key.Modifiers.HasFlag(ConsoleModifiers.Shift) ? choices.Count - 1 : 1)) % choices.Count,
                    ConsoleKey.Home => 0,
                    ConsoleKey.End => choices.Count - 1,
                    _ => selected
                };

                if (nextSelected != selected)
                {
                    selected = nextSelected;
                    PaintMenu();
                }
            }

            EraseMenu();
            dock.Dispose();

            if (echoSelection)
            {
                ConversationText.Write(console, new Text(choices[selected].Label, Style.Parse(TerminalTheme.Info)));
            }

            return choices[selected].Value;
        }
        finally
        {
            EraseMenu();
            dock.Dispose();
            console.Cursor.Show();
        }
    }

    /// <summary>Keeps approval explicitly default-negative while sharing the inline decision and history controls.</summary>
    internal static bool Confirm(IAnsiConsole console, ILocalizationService text, string title) =>
        Select<bool>(console, text,
        [
            new(false, text.Text("Common.No"), Tone: TerminalMenuTone.Muted),
            new(true, text.Text("Common.Yes"), Tone: TerminalMenuTone.Caution)
        ], title);

    #endregion
}
