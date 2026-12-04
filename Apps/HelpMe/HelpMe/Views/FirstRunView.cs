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
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Supplies passive first-run steps without accessing credentials or the network.</summary>
public interface IFirstRunView
{

    #region Methods

    /// <summary>Introduces the product before asking for the first preference.</summary>
    void RenderWelcome();

    /// <summary>Explains how to resume when terminal input is redirected.</summary>
    void RenderSetupRequired();

    /// <summary>Offers the detected language first and displays its ASCII flag.</summary>
    Task<FirstRunInput<string>> ChooseLanguageAsync(string language, CancellationToken ct);

    /// <summary>Collects a fully masked key or selects the existing credential without revealing it.</summary>
    Task<FirstRunInput<string?>> ReadKeyAsync(bool configured, bool protectedStorage, CancellationToken ct);

    /// <summary>Shows a secret-free failure and allows retrying without retyping the key.</summary>
    Task<FirstRunAction> ReadConnectionFailureAsync(string errorKey, CancellationToken ct);

    /// <summary>Collects the optional name, independent learning consent, command mode, and reviewed skills.</summary>
    Task<FirstRunInput<FirstRunPreferences>> ReadPreferencesAsync(string currentName, string assistantName,
        SettingsFeatureOverview overview, CancellationToken ct);

    /// <summary>Offers an unchecked desktop shortcut option after the privacy choices.</summary>
    Task<bool> ChooseDesktopAsync(CancellationToken ct);

    /// <summary>Closes onboarding without opening settings or starting an unrequested conversation.</summary>
    void RenderReady(string name, string guidePath);

    /// <summary>Offers the installed PDF after setup, with finishing selected by default.</summary>
    Task<bool> ChooseGuideAsync(bool openHome, CancellationToken ct);

    #endregion
}

/// <summary>Renders an open, scrolling welcome with accessible keyboard actions.</summary>
public sealed class FirstRunView(IAnsiConsole console, ILocalizationService text,
    ISensitiveDataRedactor redactor, IConsoleShellView shell) : IFirstRunView
{

    #region Methods

    /// <summary>Introduces the product before asking for the first preference.</summary>
    public void RenderWelcome()
    {
        console.WriteLine();
        console.Write(new WelcomeBanner(compact: console.Profile.Width < 52 || console.Profile.Height < 22));
        console.WriteLine();
        console.MarkupLine($"[bold {TerminalTheme.Accent}]{Markup.Escape(Icon("✨", "*") + text.Text("Oobe.Welcome"))}[/]");
        Write("Benefit");
        Write("Journey", TerminalTheme.Muted);
        console.Write(TrialNotice.Create(console, text, detailed: true));
        console.WriteLine();
        console.WriteLine();
        RenderWelcomeLinks();
    }

    #endregion

    #region Implementation

    /// <summary>Keeps the privacy and terms links within reach before connecting OpenAI.</summary>
    private void RenderWelcomeLinks()
    {
        Link(text.Text("Oobe.Privacy"), "https://umbertogiacobbi.biz/privacy/", showAddress: false);
        Link(text.Text("Oobe.Terms"), "https://umbertogiacobbi.biz/terms/", showAddress: false);
    }

    #endregion

    #region Methods

    /// <summary>Explains how to resume when terminal input is redirected.</summary>
    public void RenderSetupRequired()
    {
        RenderWelcome();
        Write("InteractiveRequired", TerminalTheme.Warning);
    }

    /// <summary>Offers the detected language first and displays its ASCII flag.</summary>
    public async Task<FirstRunInput<string>> ChooseLanguageAsync(string language, CancellationToken ct)
    {
        Step(1, "Language");
        if (console.Profile.Height >= 28 && console.Profile.Width >= 48) RenderFlag(language);
        var selected = SupportedLanguages.All.Single(item => item.Code == language);

        console.MarkupLine(Markup.Escape(text.Text("Oobe.Detected", selected.NativeName)));
        var choice = await ChooseAsync<LanguageChoice>(
        [
            new(LanguageChoice.Keep, text.Text("Oobe.KeepLanguage", selected.NativeName)),
            new(LanguageChoice.Change, text.Text("Oobe.ChangeLanguage")),
            new(LanguageChoice.Exit, text.Text("Oobe.Exit"))
        ], ct).ConfigureAwait(false);

        if (choice == LanguageChoice.Exit)
        {
            return new(FirstRunAction.Exit, language);
        }

        if (choice == LanguageChoice.Change)
        {
            var languages = SupportedLanguages.All.OrderByDescending(item => item.Code == language).ToArray();

            language = await ChooseAsync(languages.Select(item => new TerminalMenuChoice<string>(
                item.Code, item.NativeName)).ToArray(), ct).ConfigureAwait(false);
            text.SetLanguage(language);
            RenderFlag(language);
        }

        return new(FirstRunAction.Next, language);
    }

    /// <summary>Collects a fully masked key or selects the existing credential without revealing it.</summary>
    public async Task<FirstRunInput<string?>> ReadKeyAsync(bool configured, bool protectedStorage, CancellationToken ct)
    {
        Step(2, "Connect");
        if (configured)
        {
            Write("ExistingKey");
            Write("Cost", TerminalTheme.Muted);
        }
        else
        {
            Write("KeyHelp");
            RenderConnectionIntro(protectedStorage);
        }
        TerminalMenuChoice<CredentialChoice>[] choices = configured
            ?
            [
                new(CredentialChoice.VerifyExisting, text.Text("Oobe.VerifyExisting")),
                new(CredentialChoice.EnterKey, text.Text("Oobe.ReplaceKey")),
                new(CredentialChoice.Back, text.Text("Oobe.Back"), Tone: TerminalMenuTone.Muted),
                new(CredentialChoice.Exit, text.Text("Oobe.Exit"))
            ]
            :
            [
                new(CredentialChoice.EnterKey, text.Text("Oobe.EnterKey")),
                new(CredentialChoice.Back, text.Text("Oobe.Back"), Tone: TerminalMenuTone.Muted),
                new(CredentialChoice.Exit, text.Text("Oobe.Exit"))
            ];
        var choice = await ChooseAsync(choices, ct).ConfigureAwait(false);

        if (choice == CredentialChoice.Exit) { return new(FirstRunAction.Exit, null); }

        if (choice == CredentialChoice.Back) { return new(FirstRunAction.Back, null); }

        if (choice == CredentialChoice.VerifyExisting) { return new(FirstRunAction.Next, null); }

        if (configured) RenderConnectionIntro(protectedStorage);

        var key = await new TextPrompt<string>($"{Markup.Escape(text.Text("Oobe.KeyLabel").PadLeft(18))}  ")
            .Secret('•').AllowEmpty()
            .Validate(value => string.IsNullOrWhiteSpace(value) || (!value.Contains('*') && OpenAiKeyPolicy.IsPlausible(value.Trim()))
                ? ValidationResult.Success() : ValidationResult.Error(text.Text("Oobe.InvalidKey")))
            .ShowAsync(console, ct).ConfigureAwait(false);

        console.WriteLine();

        return string.IsNullOrWhiteSpace(key)
            ? new(FirstRunAction.Back, null) : new(FirstRunAction.Next, key.Trim());
    }

    #endregion

    #region Implementation

    /// <summary>Places the key guidance beside an adaptive OpenAI ASCII mark on wide terminals.</summary>
    private void RenderConnectionIntro(bool protectedStorage)
    {
        var content = new Rows(
            new Markup($"[{TerminalTheme.Muted}]{Markup.Escape(text.Text("Oobe." + (protectedStorage ? "Vault" : "SessionStorage")))}[/]"),
            new Text(" "),
            new Markup($"[underline {TerminalTheme.Info} link=https://platform.openai.com/api-keys]"
                + $"{Markup.Escape(text.Text("Oobe.Portal"))}[/]"),
            new Markup($"[underline {TerminalTheme.Info} link=https://developers.openai.com/api/docs/quickstart#create-and-export-an-api-key]"
                + $"{Markup.Escape(text.Text("Oobe.Guide"))}[/]"),
            new Text(" "),
            new Markup($"[{TerminalTheme.Muted}]{Markup.Escape(text.Text("Oobe.Example"))}[/]"),
            new Markup($"[{TerminalTheme.Muted}]{Markup.Escape(text.Text("Oobe.Cost"))}[/]"));

        if (console.Profile.Width >= 110)
        {
            var detailed = console.Profile.Width >= 145;
            var logoWidth = detailed
                ? OpenAiAsciiLogo.DetailedColumnWidth
                : OpenAiAsciiLogo.CompactColumnWidth;
            var grid = new Grid()
                .AddColumn(new GridColumn { Width = console.Profile.Width - logoWidth - 10 })
                .AddColumn(new GridColumn { Width = logoWidth });

            grid.AddRow(content, OpenAiAsciiLogo.Create(detailed));
            console.Write(grid);
        }
        else
        {
            console.Write(content);
        }

        console.WriteLine();
    }

    #endregion

    #region Methods

    /// <summary>Shows a secret-free failure and allows retrying without retyping the key.</summary>
    public async Task<FirstRunAction> ReadConnectionFailureAsync(string errorKey, CancellationToken ct)
    {
        Write(errorKey, TerminalTheme.Warning);
        Link(text.Text("Oobe.Portal"), "https://platform.openai.com/api-keys");
        Link(text.Text("Oobe.Billing"), "https://platform.openai.com/settings/organization/billing/overview");

        return await ChooseAsync<FirstRunAction>(
        [
            new(FirstRunAction.Next, text.Text("Oobe.Retry")),
            new(FirstRunAction.Back, text.Text("Oobe.ReplaceKey"), Tone: TerminalMenuTone.Muted),
            new(FirstRunAction.Exit, text.Text("Oobe.Exit"))
        ], ct).ConfigureAwait(false);
    }

    /// <summary>Collects the optional name, independent learning consent, command mode, and reviewed skills.</summary>
    public async Task<FirstRunInput<FirstRunPreferences>> ReadPreferencesAsync(string currentName, string assistantName,
        SettingsFeatureOverview overview, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(overview);
        Step(3, "Personalize");
        Section("👋", "Name");
        Write("NameHelp");
        var nameLabel = text.Text("Oobe.NameLabel");
        var assistantLabel = text.Text("Settings.AssistantName");
        var labelWidth = Math.Max(TerminalText.Width(nameLabel), TerminalText.Width(assistantLabel));
        var name = await ReadNameAsync(nameLabel, labelWidth, currentName, ct).ConfigureAwait(false);

        Write("AssistantNameHelp");
        var selectedAssistantName = await ReadNameAsync(assistantLabel, labelWidth, assistantName, ct).ConfigureAwait(false);
        if (selectedAssistantName.Length == 0) selectedAssistantName = assistantName;

        Section("🧠", "Memory");
        Write("MemoryHelp");
        var enabled = await YesNoAsync("EnableMemory", overview.Settings.Enabled, ct).ConfigureAwait(false);
        var capture = false;

        if (enabled)
        {
            Write("RecordingHelp", TerminalTheme.Muted);
            capture = await YesNoAsync("EnableRecording", false, ct).ConfigureAwait(false);
        }
        else
        {
            Write("RecordingOff", TerminalTheme.Muted);
        }

        Write("HistoryNotice", TerminalTheme.Muted);

        if ((overview.Settings.Enabled && !enabled) || (overview.Settings.CaptureObservations && !capture))
        {
            Write("ClearLearning", TerminalTheme.Warning);

            if (!await YesNoAsync("ConfirmClear", false, ct).ConfigureAwait(false))
            {
                return new(FirstRunAction.Back, new(name, selectedAssistantName, enabled, capture, false, []));
            }
        }

        var selectedSkills = Array.Empty<string>();

        if (enabled)
        {
            Section("🧩", "SkillTitle");
            Write("SkillHelp");
            var available = overview.Skills.Where(item => item.Skill.Origin == "bundled"
                && item.Skill.UnavailableReason is null).ToArray();

            if (available.Length == 0)
            {
                Write("SkillsEmpty", TerminalTheme.Muted);
            }
            else if (await YesNoAsync("EnableSkills", false, ct).ConfigureAwait(false))
            {
                selectedSkills = await SelectSkillsAsync(available, ct).ConfigureAwait(false);
            }
        }

        Section("🛡", "CommandMode");
        Write("DirectNotice", TerminalTheme.Muted);
        var confirmCommands = await ChooseAsync<bool>(
        [
            new(false, text.Text("Oobe.AutoCommands")),
            new(true, text.Text("Oobe.ManualCommands"))
        ], ct).ConfigureAwait(false);

        return new(FirstRunAction.Next, new(name, selectedAssistantName, enabled, capture, confirmCommands, selectedSkills));
    }

    #endregion

    #region Implementation

    /// <summary>Separates related onboarding choices with a short theme gradient and an explicit icon.</summary>
    private void Section(string emoji, string key)
    {
        console.WriteLine();
        console.Write(new ThemeSeparator(Icon(emoji, ">") + text.Text("Oobe." + key),
            TerminalTheme.Accent, Math.Min(console.Profile.Width, 88)));
        console.WriteLine();
    }

    /// <summary>Lists only inspected, usable skill packages and returns exactly the user's checked names.</summary>
    private async Task<string[]> SelectSkillsAsync(SettingsSkillState[] available, CancellationToken ct)
    {
        var choices = available.Select(item => new TerminalMenuChoice<SettingsSkillState>(
            item, Icon(item.Skill.Icon, "*") + SkillLabel(item.Skill), item.Skill.Name)).ToArray();
        var selected = await TerminalChoiceMenu.SelectManyAsync(console, choices, ct,
            text.Text("Oobe.SkillsPrompt"), text.Text("Oobe.SkillsInstructions")).ConfigureAwait(false);
        var names = selected.Select(item => item.Skill.Name).ToArray();

        console.MarkupLine($"[{TerminalTheme.Success}]{Markup.Escape(text.Text("Oobe.SkillsSelected", names.Length))}[/]");

        foreach (var item in selected)
        {
            console.MarkupLine($"  [{TerminalTheme.Primary}]{Markup.Escape(Icon(item.Skill.Icon, "*") + SkillLabel(item.Skill))}[/]");
        }

        return names;
    }

    /// <summary>Uses translated bundled names while preserving each skill's stable package identity.</summary>
    private string SkillLabel(SkillDefinition skill)
    {
        var key = "Lab.SkillName." + skill.Name;
        var label = text.Text(key);

        return label == key ? skill.Name : label;
    }

    #endregion

    #region Methods

    /// <summary>Offers an unchecked desktop shortcut option after the privacy choices.</summary>
    public async Task<bool> ChooseDesktopAsync(CancellationToken ct)
    {
        console.WriteLine();
        console.MarkupLine($"[{TerminalTheme.Muted}]{Markup.Escape(text.Text("Home.DesktopHelp"))}[/]");
        var label = text.Text("Home.Desktop");
        var selected = await TerminalChoiceMenu.SelectManyAsync(console,
            [new TerminalMenuChoice<string>(label, label)], ct,
            TerminalTheme.IconPrefix(shell.Options, "🖥️", ">") + label,
            text.Text("Home.CheckboxHelp")).ConfigureAwait(false);

        return selected.Count > 0;
    }

    /// <summary>Closes onboarding without opening settings or starting an unrequested conversation.</summary>
    public void RenderReady(string name, string guidePath)
    {
        console.WriteLine();
        RenderStepProgress(3);
        TerminalTheme.WriteRule(console, text.Text("Oobe.Ready"), TerminalTheme.Success);
        console.MarkupLine($"[bold {TerminalTheme.Primary}]{Markup.Escape(string.IsNullOrEmpty(name)
            ? text.Text("Oobe.Thanks") : text.Text("Oobe.ThanksName", name))}[/]");
        Link(text.Text("Guide.Title"), new Uri(guidePath).AbsoluteUri, showAddress: false);
        Write("ChangeLater", TerminalTheme.Muted);
        console.WriteLine();
    }

    /// <summary>Offers the installed PDF after setup, with finishing selected by default.</summary>
    public Task<bool> ChooseGuideAsync(bool openHome, CancellationToken ct) => ChooseAsync<bool>(
    [
        new(false, text.Text(openHome ? "Oobe.OpenHome" : "Guide.Finish")),
        new(true, text.Text("Guide.Open"))
    ], ct);

    #endregion

    #region Implementation

    /// <summary>Marks completed stages and highlights the active stage without clearing scrollback.</summary>
    private void Step(int number, string title)
    {
        console.WriteLine();
        RenderStepProgress(number - 1);
        console.MarkupLine($"[bold {TerminalTheme.Primary}]{Markup.Escape(text.Text("Oobe." + title))}[/] "
            + $"[{TerminalTheme.Muted}]{Markup.Escape(text.Text("Oobe.Step", number))}[/]");
        console.WriteLine();
    }

    /// <summary>Draws three progress segments with phase labels when the terminal has room.</summary>
    private void RenderStepProgress(int completed)
    {
        string[] labels = [text.Text("Oobe.Language"), text.Text("Oobe.Connect"), text.Text("Oobe.Personalize")];
        var showLabels = labels.Sum(TerminalText.Width) + 22 <= console.Profile.Width;
        for (var index = 0; index < labels.Length; index++)
        {
            var (mark, color) = index < completed ? ("====", TerminalTheme.Success)
                : index == completed ? ("===>", TerminalTheme.Accent) : ("....", TerminalTheme.Muted);
            console.Write(new Text(mark + (showLabels ? " " + labels[index] : string.Empty), Style.Parse(color)));
            if (index < labels.Length - 1) console.Write(new Text("   "));
        }
        console.WriteLine();
    }

    /// <summary>Writes escaped localized text in the shared palette.</summary>
    private void Write(string key, string? color = null)
    {
        var copy = Markup.Escape(text.Text("Oobe." + key));

        foreach (var command in new[]
        {
            "hm --prepare-logs", "hm --learning", "hm --skills", "hm --status", "hm --setup", "hm --help"
        })
        {
            copy = copy.Replace(command, $"[bold {TerminalTheme.Info}]{command}[/]", StringComparison.Ordinal);
        }

        var line = new Grid().AddColumn(new GridColumn { Width = Math.Min(console.Profile.Width, 104) });

        line.AddRow(new Markup($"[{color ?? TerminalTheme.Primary}]{copy}[/]"));
        console.Write(line);
    }

    /// <summary>Respects the user's emoji preference and the shared one-space icon convention.</summary>
    private string Icon(string emoji, string fallback) => TerminalTheme.IconPrefix(shell.Options, emoji, fallback);

    /// <summary>Renders a terminal hyperlink together with its copyable address.</summary>
    private void Link(string label, string url, bool showAddress = true) =>
        console.MarkupLine($"[underline {TerminalTheme.Info} link={url}]{Markup.Escape(label)}[/]"
            + (showAddress ? $" [{TerminalTheme.Muted}]{Markup.Escape(url)}[/]" : string.Empty));

    /// <summary>Shows keyboard choices with the terminal's visible focus marker.</summary>
    private async Task<T> ChooseAsync<T>(IReadOnlyList<TerminalMenuChoice<T>> choices, CancellationToken ct)
    {
        var selected = await TerminalChoiceMenu.SelectChoiceAsync(console, choices, ct).ConfigureAwait(false);

        console.MarkupLine($"[{TerminalTheme.Muted}]{Markup.Escape(selected.Label)}[/]");

        return selected.Value;
    }

    /// <summary>Places the intended default first without implicitly accepting consent.</summary>
    private async Task<bool> YesNoAsync(string title, bool initial, CancellationToken ct)
    {
        Write(title, TerminalTheme.Accent);
        TerminalMenuChoice<bool>[] choices = initial
            ? [new(true, text.Text("Common.Yes")), new(false, text.Text("Common.No"))]
            : [new(false, text.Text("Common.No")), new(true, text.Text("Common.Yes"))];
        var selected = await ChooseAsync(choices, ct).ConfigureAwait(false);

        console.WriteLine();

        return selected;
    }

    #endregion

    #region Types

    /// <summary>Identifies a supported language in the first-run language picker.</summary>
    private enum LanguageChoice { Keep, Change, Exit }

    /// <summary>Identifies a credential action during first-run setup.</summary>
    private enum CredentialChoice { VerifyExisting, EnterKey, Back, Exit }

    #endregion

    #region Implementation

    /// <summary>Reads a name next to a label aligned by visible terminal cells.</summary>
    private async Task<string> ReadNameAsync(string label, int labelWidth, string currentValue, CancellationToken ct)
    {
        var padding = new string(' ', labelWidth - TerminalText.Width(label));
        var prompt = new TextPrompt<string>($"{padding}{Markup.Escape(label)}: ")
            .AllowEmpty().Validate(ValidateName);
        if (!string.IsNullOrEmpty(currentValue)) prompt.DefaultValue(currentValue);

        var value = await prompt.ShowAsync(console, ct).ConfigureAwait(false);
        return PreferredNamePolicy.Normalize(value, redactor);
    }

    /// <summary>Validates a nickname without echoing rejected text.</summary>
    private ValidationResult ValidateName(string value)
    {
        try { PreferredNamePolicy.Normalize(value, redactor); return ValidationResult.Success(); }
        catch (ArgumentException) { return ValidationResult.Error(text.Text("Setup.PreferredNameInvalid")); }
    }

    /// <summary>Draws compact language flags with ASCII glyphs and colors.</summary>
    private void RenderFlag(string language)
    {
        IEnumerable<string> rows = language switch
        {
            "it" => Enumerable.Repeat("[green]||||||[/][white]||||||[/][red]||||||[/]", 5),
            "fr" => Enumerable.Repeat("[blue]||||||[/][white]||||||[/][red]||||||[/]", 5),
            "de" => ["[white on black]==================[/]", "[white on black]==================[/]", "[red]==================[/]", "[yellow]==================[/]", "[yellow]==================[/]"],
            "es" => ["[red]==================[/]", "[yellow]==================[/]", "[yellow]==================[/]", "[yellow]==================[/]", "[red]==================[/]"],
            "vi" => ["[red]==================[/]", "[red]========[/][yellow]*[/][red]=========[/]", "[red]======[/][yellow]*****[/][red]=======[/]", "[red]=======[/][yellow]* *[/][red]========[/]", "[red]==================[/]"],
            _ => ["[white on blue]* * * *[/][red]===========[/]", "[white on blue] * * * [/][white]===========[/]", "[white on blue]* * * *[/][red]===========[/]", "[white]==================[/]", "[red]==================[/]"]
        };

        foreach (var row in rows) { console.MarkupLine("  " + row); }

        console.WriteLine();
    }

    #endregion
}
