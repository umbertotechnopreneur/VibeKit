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


using HelpMe.Models;
using HelpMe.Services;
using HelpMe.Views;
using Spectre.Console;

namespace HelpMe.Tests;

/// <summary>Verifies home view behavior.</summary>
public sealed class HomeViewTests
{

    #region Methods

    /// <summary>Accepts each destination immediately, including digits typed with Shift on international keyboards.</summary>
    [Theory]
    [InlineData('1', HomeAction.Chat, false)]
    [InlineData('2', HomeAction.Script, false)]
    [InlineData('3', HomeAction.Diagnose, true)]
    [InlineData('4', HomeAction.Memories, false)]
    [InlineData('5', HomeAction.Skills, false)]
    [InlineData('6', HomeAction.Settings, false)]
    [InlineData('7', HomeAction.Help, false)]
    [InlineData('8', HomeAction.Catalog, false)]
    [InlineData('0', HomeAction.Exit, false)]
    public async Task NumberSelectsWithoutEnter(char digit, HomeAction expected, bool shift)
    {
        var keys = new Queue<ConsoleKeyInfo>([new(digit, (ConsoleKey)((int)ConsoleKey.D0 + digit - '0'), shift, false, false)]);
        var view = CreateView(keys);

        Assert.Equal(expected, await view.ChooseAsync(default));
        Assert.Empty(keys);
    }

    /// <summary>Ignores unrelated keys and modified shortcuts rather than entering an unintended workflow.</summary>
    [Fact]
    public async Task InvalidKeysDoNotSelectAndEscapeExits()
    {
        var keys = new Queue<ConsoleKeyInfo>([
            new('x', ConsoleKey.X, false, false, false),
            new('2', ConsoleKey.D2, false, false, true),
            new('\u001b', ConsoleKey.Escape, false, false, false)]);
        var view = CreateView(keys);

        Assert.Equal(HomeAction.Exit, await view.ChooseAsync(default));
        Assert.Empty(keys);
    }

    /// <summary>Every user-facing CLI command has a launchable task with translated fields and valid arguments.</summary>
    [Fact]
    public void CatalogCoversEveryCliAction()
    {
        var text = new LocalizationService();
        var parser = new CommandLineParser(text);
        var commands = new HashSet<AppCommand>();
        foreach (var entry in HomeCommandCatalog.All)
        {
            var fields = entry.Fields ?? [];
            foreach (var language in SupportedLanguages.All)
            {
                foreach (var key in fields.Select(field => field.LabelKey).Append(entry.LabelKey).Append(entry.HelpKey))
                    Assert.True(UiTextCatalog.TryGet(key, language.Code, out _), key);
            }
            foreach (var fillOptional in new[] { false, true })
            {
                var values = fields.Select(field => field.Optional && !fillOptional ? "" : field.Option == "--resume"
                    ? "123456781234123412341234567890ab" : "sample with spaces").ToArray();
                var result = parser.Parse(entry.Bind(values));
                Assert.True(result.Succeeded, string.Join(' ', entry.Arguments) + " " + result.Error);
                commands.Add(result.Options!.Command);
            }
        }
        Assert.Equal(Enum.GetValues<AppCommand>().Where(command => command != AppCommand.Main).Order(), commands.Order());
    }

    /// <summary>Searches by intent in Italian and preserves command-like text as a literal request.</summary>
    [Fact]
    public void CatalogMatchesTasksAndKeepsRequestsLiteral()
    {
        var text = new LocalizationService();
        text.SetLanguage("it");
        Assert.Equal("--costs", HomeCommandCatalog.Find("quanto ho speso", key => text.Text(key), text.Culture)[0].Arguments[0]);
        Assert.Empty(HomeCommandCatalog.Find("zzxxyy", key => text.Text(key), text.Culture));
        var script = HomeCommandCatalog.All.Single(entry => entry.Arguments[0] == "--script");
        var result = new CommandLineParser(text).Parse(script.Bind(["--yes", "input file", "output file"]));
        Assert.True(result.Succeeded);
        Assert.False(result.Options!.Yes);
        Assert.Equal("--yes", result.Options.Query);
        Assert.Equal("input file", result.Options.InputFile);
        Assert.Equal("output file", result.Options.OutputFile);
    }

    /// <summary>Arrow keys move focus and Enter activates the highlighted destination.</summary>
    [Fact]
    public async Task ArrowThenEnterOpensHighlightedItem()
    {
        var keys = new Queue<ConsoleKeyInfo>([
            new('\0', ConsoleKey.DownArrow, false, false, false),
            new('\r', ConsoleKey.Enter, false, false, false)]);
        Assert.Equal(HomeAction.Script, await CreateView(keys).ChooseAsync(default));
    }

    #endregion

    #region Implementation

    /// <summary>Provides deterministic keyboard input without opening a terminal or allowing an implicit Enter.</summary>
    private static HomeView CreateView(Queue<ConsoleKeyInfo> keys)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(new StringWriter())
        });
        console.Profile.Width = 80;
        var input = TestProxy.Create<IAnsiConsoleInput>((method, _) => method.Name == "ReadKeyAsync"
            ? Task.FromResult<ConsoleKeyInfo?>(keys.Dequeue())
            : throw new InvalidOperationException("Unexpected keyboard operation: " + method.Name));
        var sessionInput = new EscapeAwareConsoleInput(input, CancellationToken.None);
        var wrapped = TestProxy.Create<IAnsiConsole>((method, args) => method.Name == "get_Input"
            ? sessionInput : method.Invoke(console, args));
        var text = new LocalizationService();
        var shell = TestProxy.Create<IConsoleShellView>((method, _) => method.Name == "get_Options"
            ? new ConsoleRenderOptions(NoAnimation: true, NoEmoji: true)
            : throw new InvalidOperationException("Unexpected shell operation: " + method.Name));
        return new HomeView(wrapped, text, shell);
    }

    #endregion
}
