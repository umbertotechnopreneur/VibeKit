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

namespace HelpMe.Views;

/// <summary>Identifies the user's requested destination without coupling the menu to workflow execution.</summary>
public enum HomeAction { Exit, Chat, Script, Diagnose, Memories, Skills, Settings, Help }

/// <summary>Provides the numbered home menu and bounded prompts for destinations that need input.</summary>
public interface IHomeView
{

    #region Methods

    /// <summary>Opens the focused destination with Enter or jumps directly to a numbered destination.</summary>
    Task<HomeAction> ChooseAsync(CancellationToken ct);

    /// <summary>Collects a request for a script or an error, with an empty response returning to the menu.</summary>
    Task<string> ReadRequestAsync(HomeAction action, int maximumCharacters, CancellationToken ct);

    /// <summary>Gives redirected invocations a short useful response without waiting for keyboard input.</summary>
    void RenderNonInteractive();

    #endregion
}

/// <summary>Replaces the no-argument text wall with a compact keyboard menu and a shared ASCII banner.</summary>
public sealed class HomeView(IAnsiConsole console, ILocalizationService text, IConsoleShellView shell) : IHomeView
{

    #region Fields

    private HomeAction _selected = HomeAction.Chat;
    private bool _opened;
    private const string WebsiteUrl = "https://umbertogiacobbi.biz";
    private const string RepositoryUrl = "https://github.com/umbertotechnopreneur/PromptMeUp";

    #endregion

    #region Methods

    /// <summary>Waits for a single numbered key without requiring Enter or clearing terminal history.</summary>
    public async Task<HomeAction> ChooseAsync(CancellationToken ct)
    {
        var compact = console.Profile.Height < 32;
        if (!_opened)
        {
            WelcomeBanner.Render(console, compact);
            console.MarkupLine($"[{TerminalTheme.Muted}][link={WebsiteUrl}]Umberto Giacobbi[/] · [link={RepositoryUrl}]GitHub[/][/]");
            _opened = true;
        }
        console.WriteLine();
        TerminalTheme.WriteRule(console, text.Text("Home.Question"), TerminalTheme.Primary);
        var rows = new[]
        {
            ("💬", "Chat"), ("📝", "Script"), ("🔎", "Diagnose"), ("🧠", "Memories"),
            ("🧩", "Skills"), ("⚙️", "Settings"), ("❓", "Help")
        };
        var showDescriptions = !compact;
        var choices = rows.Select((row, index) => new TerminalMenuChoice<int>(index + 1,
            TerminalTheme.IconPrefix(shell.Options, row.Item1, ">") + text.Text("Home." + row.Item2),
            text.Text("Home." + row.Item2 + "Hint")))
            .Append(new(0, text.Text("Home.Exit"))).ToArray();
        var selectedIndex = Array.FindIndex(choices, choice => choice.Value == (int)_selected);
        console.MarkupLine($"[{TerminalTheme.Muted}]{Markup.Escape(text.Text("Home.Hint"))}[/]");
        await console.Live(TerminalChoiceMenu.Numbered(choices, showDescriptions, selectedIndex))
            .AutoClear(true).StartAsync(async context =>
            {
                while (true)
                {
                    var key = await (console.Input is EscapeAwareConsoleInput input
                        ? input.ReadRawKeyAsync(intercept: true, ct)
                        : console.Input.ReadKeyAsync(intercept: true, ct)).ConfigureAwait(false);
                    if (key is null || key.Value.Key == ConsoleKey.Escape)
                    {
                        _selected = HomeAction.Exit;
                        return;
                    }
                    if ((key.Value.Modifiers & (ConsoleModifiers.Control | ConsoleModifiers.Alt)) != 0) continue;
                    if (key.Value.KeyChar is >= '0' and <= '7')
                    {
                        _selected = (HomeAction)(key.Value.KeyChar - '0');
                        return;
                    }
                    if (key.Value.Key == ConsoleKey.Enter)
                    {
                        _selected = (HomeAction)choices[selectedIndex].Value;
                        return;
                    }
                    if (key.Value.Key is not (ConsoleKey.UpArrow or ConsoleKey.DownArrow)) continue;

                    var direction = key.Value.Key == ConsoleKey.UpArrow ? -1 : 1;
                    selectedIndex = (selectedIndex + direction + choices.Length) % choices.Length;
                    context.UpdateTarget(TerminalChoiceMenu.Numbered(choices, showDescriptions, selectedIndex));
                    context.Refresh();
                }
            }).ConfigureAwait(false);
        return _selected;
    }

    /// <summary>Collects a request for a script or an error, with an empty response returning to the menu.</summary>
    public Task<string> ReadRequestAsync(HomeAction action, int maximumCharacters, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var title = action switch
        {
            HomeAction.Script => "Home.ScriptRequest",
            HomeAction.Diagnose => "Home.ErrorRequest",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };

        console.MarkupLine($"[{TerminalTheme.Muted}]{Markup.Escape(text.Text("Home.InputHelp"))}[/]");
        console.MarkupLine($"[bold {TerminalTheme.Accent}]{Markup.Escape(text.Text(title))}[/]");

        return Task.FromResult(new MultilineChatPrompt(console, text).Read("›", maximumCharacters, isHomeRequest: true));
    }

    /// <summary>Gives redirected invocations a short useful response without waiting for keyboard input.</summary>
    public void RenderNonInteractive() => console.MarkupLine(Markup.Escape(text.Text("Home.Redirected")));

    #endregion
}
