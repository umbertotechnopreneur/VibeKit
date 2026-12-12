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


using HelpMe.Models;
using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Finds CLI tasks by intent and collects their inputs without running processes in the view.</summary>
internal sealed class HomeCommandCatalogView(IAnsiConsole console, ILocalizationService text, ConsoleRenderOptions options)
{
    /// <summary>Collects a task and its arguments, allowing the user to back out before dispatch.</summary>
    internal async Task<string[]?> ChooseAsync(int maximumCharacters, CancellationToken ct)
    {
        HomeCommand? command = null;
        if (FullscreenViewport.CanUse(console))
            FullscreenViewport.Run(console, () => command = Browse(ct));
        else
            command = await BrowseScrollingAsync(ct).ConfigureAwait(false);
        if (command is null) return null;

        TerminalTheme.WriteRule(console, text.Text(command.LabelKey), TerminalTheme.Accent);
        console.WriteLine("hm " + string.Join(' ', command.Arguments));
        var values = new List<string>();
        foreach (var field in command.Fields ?? [])
        {
            var label = text.Text(field.LabelKey);
            if (field.Optional) label += " (" + text.Text("Catalog.Optional") + ")";
            var prompt = new TextPrompt<string>(Markup.Escape(label) + " ").AllowEmpty()
                .Validate(value => value.Length > maximumCharacters
                    ? ValidationResult.Error(Markup.Escape(text.Text("Chat.InputTooLong", maximumCharacters)))
                    : !field.Optional && string.IsNullOrWhiteSpace(value)
                        ? ValidationResult.Error(Markup.Escape(label)) : ValidationResult.Success());
            values.Add(await prompt.ShowAsync(console, ct).ConfigureAwait(false));
        }
        if (command.Arguments[0] == "--reset")
        {
            var confirmation = await TerminalChoiceMenu.SelectActionAsync<bool>(console, text,
                [new(false, text.Text("Common.Cancel"), Tone: TerminalMenuTone.Negative),
                 new(true, text.Text(command.LabelKey), Tone: TerminalMenuTone.Positive)], ct).ConfigureAwait(false);
            if (!confirmation.Value) return null;
        }
        return command.Bind(values);
    }

    /// <summary>Filters tasks on each keystroke in an alternate buffer, retaining the selection on resize.</summary>
    private HomeCommand? Browse(CancellationToken ct)
    {
        var keyboard = new FullscreenInput(console, text);
        var query = "";
        var index = 0;
        var matches = HomeCommandCatalog.All;
        FullscreenFrame? previous = null;
        void Paint()
        {
            previous = FullscreenViewport.BeginFrame(console, previous);
            PaintFullscreen(previous.Value, query, matches, index);
        }
        while (true)
        {
            Paint();
            var key = keyboard.ReadKey(Paint, cancellationToken: ct, allowEndOfInput: true);
            if (key is null || key.Value.Key == ConsoleKey.Escape) return null;
            switch (key.Value.Key)
            {
                case ConsoleKey.Enter:
                    if (matches.Count > 0) return matches[index];
                    continue;
                case ConsoleKey.UpArrow: index = Math.Max(0, index - 1); continue;
                case ConsoleKey.DownArrow: index = Math.Max(0, Math.Min(matches.Count - 1, index + 1)); continue;
                case ConsoleKey.Backspace: if (query.Length > 0) query = query[..^1]; break;
                default:
                    if (char.IsControl(key.Value.KeyChar) || query.Length >= 128) continue;
                    query += key.Value.KeyChar;
                    break;
            }
            matches = HomeCommandCatalog.Find(query, key => text.Text(key), text.Culture);
            index = 0;
        }
    }

    /// <summary>Shows a fixed search and action bar around the results and the selected command.</summary>
    private void PaintFullscreen(FullscreenFrame frame, string query, IReadOnlyList<HomeCommand> matches, int index)
    {
        if (frame.Width < 60 || frame.Height < 20)
        {
            console.Write(new FormSurface(new FullscreenLine(text.Text("Form.TooSmall"), Style.Parse(TerminalTheme.Warning))));
            return;
        }

        const int noticeRows = FullscreenFooter.NoticeRows;
        var width = frame.Width - 5;
        var split = width >= 88;
        var listWidth = split ? width / 2 : width;
        var pageSize = frame.Height - FullscreenHeader.Height - FullscreenFooter.Height(noticeRows) - (split ? 3 : 6);
        var first = Math.Clamp(index - pageSize / 2, 0, Math.Max(0, matches.Count - pageSize));
        var last = Math.Min(first + pageSize, matches.Count);
        var primary = Style.Parse(TerminalTheme.Primary);
        var focus = Style.Parse($"bold {TerminalTheme.SelectionForeground} on {TerminalTheme.SelectionBackground}");
        var rows = new List<IRenderable>();

        for (var row = first; row < last; row++)
        {
            var selected = row == index;
            var label = TerminalText.Clip((selected ? "› " : "  ") + text.Text(matches[row].LabelKey), listWidth);
            if (selected) label += new string(' ', listWidth - TerminalText.Width(label));
            rows.Add(new FullscreenLine(label, selected ? focus : primary));
        }

        IRenderable results = rows.Count == 0
            ? new Text(text.Text("Catalog.Empty"), Style.Parse(TerminalTheme.Muted))
            : new Rows(rows);
        if (matches.Count > 0)
        {
            var selected = matches[index];
            var syntax = new FullscreenLine("hm " + string.Join(' ', selected.Arguments), Style.Parse("bold " + TerminalTheme.Info));
            var description = text.Text(selected.HelpKey);
            if (split)
            {
                var columns = new Grid()
                    .AddColumn(new GridColumn { Width = listWidth, Padding = new Padding(0) })
                    .AddColumn(new GridColumn { Padding = new Padding(3, 0, 0, 0) });
                columns.AddRow(results, new Rows(new ThemeSeparator(text.Text(selected.LabelKey), TerminalTheme.Accent),
                    syntax, new Text(description, primary)));
                results = columns;
            }
            else
            {
                results = new Rows(results, Text.Empty, syntax, new FullscreenLine(description, primary));
            }
        }

        var labelWidth = TerminalText.Width(text.Text("Catalog.Search")) + 3;
        var search = new Paragraph()
            .Append(text.Text("Catalog.Search") + "  ", Style.Parse("bold " + TerminalTheme.Accent))
            .Append(TerminalText.Clip(query, width - labelWidth) + "▏", primary);
        var body = new Padder(new Rows(search, new ThemeSeparator(), results), new Padding(2, 0, 2, 0));
        var range = matches.Count == 0 ? string.Empty : $"{first + 1}–{last} / {matches.Count}";
        var footer = FullscreenFooter.Create(new FullscreenLine(range, Style.Parse(TerminalTheme.Muted)),
            new TerminalShortcutHint(text.Text("Catalog.Keys"), options, [], [], width), Text.Empty);
        console.Write(FullscreenWorkspace.Create(text.Text("Home.Catalog"), options, frame.Width, body, null, footer, noticeRows,
            showRepository: true));
    }

    /// <summary>Offers the same task search when the terminal cannot open an alternate buffer.</summary>
    private async Task<HomeCommand?> BrowseScrollingAsync(CancellationToken ct)
    {
        while (true)
        {
            var query = await new TextPrompt<string>(Markup.Escape(text.Text("Catalog.Search")) + " ").AllowEmpty()
                .ShowAsync(console, ct).ConfigureAwait(false);
            var matches = HomeCommandCatalog.Find(query, key => text.Text(key), text.Culture);
            if (matches.Count == 0)
            {
                console.WriteLine(text.Text("Catalog.Empty"));
                continue;
            }
            var choices = matches.Select(command => new TerminalMenuChoice<HomeCommand?>(command, text.Text(command.LabelKey)))
                .Append(new(null, text.Text("Common.Back"))).ToArray();
            return (await TerminalChoiceMenu.SelectChoiceAsync(console, choices, ct).ConfigureAwait(false)).Value;
        }
    }
}
