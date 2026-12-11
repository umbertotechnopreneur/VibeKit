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

/// <summary>Identifies the user's requested destination without coupling the menu to workflow execution.</summary>
public enum HomeAction { Exit, Chat, Script, Diagnose, Memories, Skills, Settings, Help, Catalog, About }

/// <summary>Provides the numbered home menu and bounded prompts for destinations that need input.</summary>
public interface IHomeView
{

    #region Methods

    /// <summary>Opens the focused destination with Enter or jumps directly to a numbered destination.</summary>
    Task<HomeAction> ChooseAsync(CancellationToken ct);

    /// <summary>Finds an action by task and collects its CLI arguments as separate values.</summary>
    Task<string[]?> ChooseCommandAsync(int maximumCharacters, CancellationToken ct);

    /// <summary>Keeps the selected task's output visible until the user returns to Home.</summary>
    Task WaitForReturnAsync(CancellationToken ct);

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
    internal const int BannerMinimumHeight = 30;

    #endregion

    #region Methods

    /// <summary>Waits for a single numbered key without requiring Enter or clearing terminal history.</summary>
    public async Task<HomeAction> ChooseAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var choices = CreateChoices(text, shell.Options);
        var selectedIndex = Math.Max(0, Array.FindIndex(choices, choice => choice.Value == (int)_selected));
        if (FullscreenViewport.CanUse(console))
        {
            FullscreenViewport.Run(console, () => RunFullscreen(choices, selectedIndex, ct));
            return _selected;
        }

        var compact = console.Profile.Height < 32;
        if (!_opened)
        {
            WelcomeBanner.Render(console, compact);
            console.MarkupLine($"[{TerminalTheme.Muted}][link={WebsiteUrl}]Umberto Giacobbi[/] · [link={RepositoryUrl}]GitHub[/][/]");
            _opened = true;
        }

        console.WriteLine();
        TerminalTheme.WriteRule(console, text.Text("Home.Question"), TerminalTheme.Primary);
        var showDescriptions = !compact;
        console.Write(new TerminalShortcutHint(text.Text("Home.ViewKeys"), shell.Options, [], [], console.Profile.Width));
        console.WriteLine();
        console.MarkupLine($"[{TerminalTheme.Muted}]{Markup.Escape(text.Text("Home.Hint"))}[/]");
        async Task NavigateAsync(Action repaint)
        {
            while (true)
            {
                var key = await (console.Input is EscapeAwareConsoleInput input
                    ? input.ReadRawKeyAsync(intercept: true, ct)
                    : console.Input.ReadKeyAsync(intercept: true, ct)).ConfigureAwait(false);
                var previous = selectedIndex;
                if (ApplyKey(key, choices, ref selectedIndex)) return;
                if (selectedIndex != previous) repaint();
            }
        }

        var menu = TerminalChoiceMenu.Numbered(choices, showDescriptions, selectedIndex);
        if (console.Profile.Out.IsTerminal && console.Profile.Capabilities.Ansi)
        {
            await console.Live(menu).AutoClear(true).StartAsync(context => NavigateAsync(() =>
            {
                context.UpdateTarget(TerminalChoiceMenu.Numbered(choices, showDescriptions, selectedIndex));
                context.Refresh();
            })).ConfigureAwait(false);
        }
        else
        {
            console.Write(menu);
            await NavigateAsync(() => console.WriteLine(choices[selectedIndex].Label)).ConfigureAwait(false);
        }
        return _selected;
    }

    /// <summary>Waits for a deliberate return before the fullscreen Home covers command output.</summary>
    public async Task WaitForReturnAsync(CancellationToken ct)
    {
        console.WriteLine();
        console.WriteLine(text.Text("Home.Return"));
        while (true)
        {
            var key = console.Input is EscapeAwareConsoleInput input
                ? await input.ReadRawKeyAsync(true, ct).ConfigureAwait(false)
                : await console.Input.ReadKeyAsync(true, ct).ConfigureAwait(false);
            if (key is null || key.Value.Key is ConsoleKey.Enter or ConsoleKey.Escape) return;
        }
    }

    /// <summary>Opens the searchable command catalog from the current Home session.</summary>
    public Task<string[]?> ChooseCommandAsync(int maximumCharacters, CancellationToken ct) =>
        new HomeCommandCatalogView(console, text, shell.Options).ChooseAsync(maximumCharacters, ct);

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

    #region Implementation

    /// <summary>Repaints the disposable home screen on navigation or terminal resize.</summary>
    private void RunFullscreen(TerminalMenuChoice<int>[] choices, int selectedIndex, CancellationToken ct)
    {
        var input = new FullscreenInput(console, text);
        FullscreenFrame? previous = null;

        void Paint()
        {
            previous = FullscreenViewport.BeginFrame(console, previous);
            console.Write(CreateFullscreen(text, shell.Options, choices, selectedIndex, previous.Value));
        }

        Paint();
        while (true)
        {
            var key = input.ReadKey(Paint, cancellationToken: ct, allowEndOfInput: true);
            var oldIndex = selectedIndex;
            if (ApplyKey(key, choices, ref selectedIndex)) return;
            if (selectedIndex != oldIndex) Paint();
        }
    }

    /// <summary>Uses the same destination keys on the fullscreen and scrolling home menus.</summary>
    private bool ApplyKey(ConsoleKeyInfo? key, TerminalMenuChoice<int>[] choices, ref int selectedIndex)
    {
        if (key is null || key.Value.Key == ConsoleKey.Escape)
        {
            _selected = HomeAction.Exit;
            return true;
        }
        if ((key.Value.Modifiers & (ConsoleModifiers.Control | ConsoleModifiers.Alt)) != 0) return false;
        if (key.Value.Key is ConsoleKey.UpArrow or ConsoleKey.DownArrow)
        {
            var direction = key.Value.Key == ConsoleKey.UpArrow ? -1 : 1;
            selectedIndex = (selectedIndex + direction + choices.Length) % choices.Length;
            return false;
        }

        var action = key.Value.Key switch
        {
            ConsoleKey.Enter => (HomeAction?)choices[selectedIndex].Value,
            ConsoleKey.F1 => HomeAction.Help,
            ConsoleKey.F2 => HomeAction.About,
            _ when key.Value.KeyChar == '/' => HomeAction.Catalog,
            _ when key.Value.KeyChar is >= '0' and <= '8' => (HomeAction)(key.Value.KeyChar - '0'),
            _ => null
        };
        if (action is null) return false;
        _selected = action.Value;
        return true;
    }

    /// <summary>Builds the ordinary Home workspace with the dialog's launch item selected.</summary>
    internal static IRenderable CreateBackdrop(ILocalizationService text, ConsoleRenderOptions options, FullscreenFrame frame,
        HomeAction selected = HomeAction.Chat)
    {
        var choices = CreateChoices(text, options);
        var index = Math.Max(0, Array.FindIndex(choices, choice => choice.Value == (int)selected));
        return CreateFullscreen(text, options, choices, index, frame);
    }

    /// <summary>Builds the same localized Home destinations for interactive and passive rendering.</summary>
    private static TerminalMenuChoice<int>[] CreateChoices(ILocalizationService text, ConsoleRenderOptions options)
    {
        var rows = new[]
        {
            ("💬", "Chat"), ("📝", "Script"), ("🔎", "Diagnose"), ("🧠", "Memories"),
            ("🧩", "Skills"), ("⚙️", "Settings"), ("❓", "Help"), ("⌕", "Catalog")
        };
        return rows.Select((row, index) => new TerminalMenuChoice<int>(index + 1,
            TerminalTheme.IconPrefix(options, row.Item1, ">") + text.Text("Home." + row.Item2),
            text.Text("Home." + row.Item2 + "Hint")))
            .Append(new(0, text.Text("Home.Exit"), text.Text("Home.ExitHint"))).ToArray();
    }

    /// <summary>Fits the product wordmark, destinations and keyboard actions into the current viewport.</summary>
    private static IRenderable CreateFullscreen(ILocalizationService text, ConsoleRenderOptions options,
        TerminalMenuChoice<int>[] choices, int selectedIndex, FullscreenFrame frame)
    {
        if (frame.Width < 60 || frame.Height < 20)
        {
            return new FormSurface(new FullscreenLine(text.Text("Form.TooSmall"), Style.Parse(TerminalTheme.Warning)));
        }

        var available = frame.Width - 5;
        var showDetails = available >= 88;
        var menuWidth = showDetails ? Math.Clamp(available / 2, 42, 54) : available;
        var selected = choices[selectedIndex];
        var menu = new List<IRenderable> { new ThemeSeparator(text.Text("Home.Question"), TerminalTheme.Info) };
        for (var index = 0; index < choices.Length; index++)
        {
            var choice = choices[index];
            var focused = index == selectedIndex;
            var style = focused
                ? Style.Parse($"bold {TerminalTheme.SelectionForeground} on {TerminalTheme.SelectionBackground}")
                : Style.Parse(TerminalTheme.Primary);
            var label = TerminalText.Clip($"{(focused ? "›" : " ")} {choice.Value}  {choice.Label}", menuWidth);
            if (focused) label += new string(' ', menuWidth - TerminalText.Width(label));
            menu.Add(new FullscreenLine(label, style));
        }

        var content = new List<IRenderable>();
        if (frame.Height >= BannerMinimumHeight)
        {
            if (showDetails)
            {
                var hero = new Grid()
                    .AddColumn(new GridColumn { Padding = new Padding(0, 0, 3, 0) }.NoWrap())
                    .AddColumn(new GridColumn { Padding = new Padding(0) });
                hero.AddRow(new WelcomeBanner(),
                    new Rows(new Text(text.Text("About.Slogan"), Style.Parse(TerminalTheme.Primary)),
                        new Text("Umberto Giacobbi", Style.Parse(TerminalTheme.Muted))));
                content.Add(hero);
            }
            else
            {
                content.Add(new WelcomeBanner());
            }

            content.Add(Text.Empty);
        }

        if (showDetails)
        {
            var columns = new Grid()
                .AddColumn(new GridColumn { Width = menuWidth, Padding = new Padding(0) })
                .AddColumn(new GridColumn { Padding = new Padding(3, 0, 0, 0) });
            columns.AddRow(new Rows(menu), new Rows(
                new ThemeSeparator(selected.Label, TerminalTheme.Accent),
                new Text(selected.Detail ?? string.Empty, Style.Parse(TerminalTheme.Primary))));
            content.Add(columns);
        }
        else
        {
            content.Add(new Rows(menu));
        }

        var body = new Padder(new Rows(content), new Padding(2, 0, 2, 0));
        IRenderable notice = showDetails ? Text.Empty : new FullscreenLine(selected.Detail ?? string.Empty,
            Style.Parse(TerminalTheme.Muted));
        var keys = text.Text("Home.ViewKeys") + " · " + text.Text("Home.NavigationKeys");
        if (TerminalText.Width(keys) > available) keys = text.Text("Home.CompactKeys");
        var footer = FullscreenFooter.Create(notice, new TerminalShortcutHint(keys, options, [], [], available));
        return FullscreenWorkspace.Create(text.Text("Home.Title"), options, frame.Width, body, null, footer,
            FullscreenFooter.NoticeRows, showRepository: true, footerHeight: FullscreenFooter.SingleLineHeight);
    }

    #endregion
}
