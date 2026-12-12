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
    /// <summary>Opens a single terminal surface for the complete setup session.</summary>
    IDisposable BeginWizard();

    /// <summary>Introduces setup in terminals that use scrolling output.</summary>
    void RenderWelcome();

    /// <summary>Explains how to resume when terminal input is redirected.</summary>
    void RenderSetupRequired();

    /// <summary>Offers the detected language and the other supported languages.</summary>
    Task<FirstRunInput<string>> ChooseLanguageAsync(string language, CancellationToken ct);

    /// <summary>Collects a fully masked key or selects an existing credential.</summary>
    Task<FirstRunInput<string?>> ReadKeyAsync(bool configured, bool protectedStorage, CancellationToken ct);

    /// <summary>Shows connection progress while the caller verifies the credential.</summary>
    Task<ConnectionTestResult> VerifyConnectionAsync(Func<Task<ConnectionTestResult>> verify);

    /// <summary>Displays a safe result from the setup workflow.</summary>
    void RenderWizardNotice(string message, bool error = false);

    /// <summary>Shows a secret-free failure and allows retrying without retyping the key.</summary>
    Task<FirstRunAction> ReadConnectionFailureAsync(string errorKey, CancellationToken ct);

    /// <summary>Collects the optional names, separate learning consent, skills, and command mode.</summary>
    Task<FirstRunInput<FirstRunPreferences>> ReadPreferencesAsync(string currentName, string assistantName,
        SettingsFeatureOverview overview, CancellationToken ct);

    /// <summary>Offers an unchecked desktop shortcut option.</summary>
    Task<bool> ChooseDesktopAsync(CancellationToken ct);

    /// <summary>Prepares the completed setup page and its guide link.</summary>
    void RenderReady(string name, string guidePath);

    /// <summary>Offers a practice command, the normal destination, or the guide.</summary>
    Task<FirstRunDestination> ChooseDestinationAsync(bool openHome, CancellationToken ct);
}

/// <summary>Renders the complete wizard in one alternate buffer, with ordinary scrolling prompts as a fallback.</summary>
public sealed class FirstRunView(IAnsiConsole console, ILocalizationService text,
    ISensitiveDataRedactor redactor, IConsoleShellView shell) : IFirstRunView
{
    private FirstRunOverlayPainter? _painter;
    private FirstRunPopupInput? _inputs;
    private bool InOverlay => _painter is not null;
    private (string Text, bool Error)? _notice;
    private (string Name, string GuidePath)? _ready;

    /// <summary>Opens one screen buffer and restores the caller's scrollback when setup ends.</summary>
    public IDisposable BeginWizard()
    {
        if (FullscreenViewport.CanUse(console))
        {
            _painter = new FirstRunOverlayPainter(console, text, shell);
            _inputs = new FirstRunPopupInput(console, text, shell.Options);
            console.WriteAnsi("\u001b[?1049h");
            console.Cursor.Hide();
        }

        return new WizardScope(() =>
        {
            if (InOverlay)
            {
                try { console.WriteAnsi(writer => writer.ResetStyle()); }
                finally
                {
                    console.WriteAnsi("\u001b[?1049l");
                    console.Cursor.Show();
                }
            }

            _inputs = null;
            _painter = null;
            _notice = null;
            _ready = null;
        });
    }

    /// <summary>Introduces the product when the terminal uses scrolling prompts.</summary>
    public void RenderWelcome()
    {
        if (InOverlay) return;
        console.WriteLine();
        console.Write(new WelcomeBanner(compact: console.Profile.Width < 52 || console.Profile.Height < 22));
        console.Write(Details(new Text(text.Text("Oobe.Welcome"), Style.Parse($"bold {TerminalTheme.Accent}")),
            Copy("Benefit"), Copy("Journey", TerminalTheme.Muted), TrialNotice.Create(console, text, detailed: true),
            WelcomeLinks()));
        console.WriteLine();
    }

    /// <summary>Explains how to resume when terminal input is redirected.</summary>
    public void RenderSetupRequired()
    {
        RenderWelcome();
        console.Write(Copy("InteractiveRequired", TerminalTheme.Warning));
        console.WriteLine();
    }

    /// <summary>Offers the detected language and applies an explicitly selected alternative.</summary>
    public async Task<FirstRunInput<string>> ChooseLanguageAsync(string language, CancellationToken ct)
    {
        var selected = SupportedLanguages.All.Single(item => item.Code == language);
        var detected = new Text(text.Text("Oobe.Detected", selected.NativeName));
        IRenderable detail = InOverlay
            ? Details(detected, TrialNotice.Create(console, text, detailed: true), WelcomeLinks())
            : detected;
        Heading(0, "Language");
        var choice = await ChooseAsync<LanguageChoice>(0, "Language", detail,
        [
            new(LanguageChoice.Keep, text.Text("Oobe.KeepLanguage", selected.NativeName), Tone: TerminalMenuTone.Positive),
            new(LanguageChoice.Change, text.Text("Oobe.ChangeLanguage")),
            new(LanguageChoice.Exit, text.Text("Oobe.Exit"), Tone: TerminalMenuTone.Negative)
        ], ct).ConfigureAwait(false);

        if (choice == LanguageChoice.Exit) return new(FirstRunAction.Exit, language);
        if (choice == LanguageChoice.Change)
        {
            var languages = SupportedLanguages.All.OrderByDescending(item => item.Code == language).ToArray();
            language = await ChooseAsync(0, "Language", Text.Empty, languages.Select(item =>
                new TerminalMenuChoice<string>(item.Code, item.NativeName)).ToArray(), ct, actions: false).ConfigureAwait(false);
            text.SetLanguage(language);
        }

        return new(FirstRunAction.Next, language);
    }

    /// <summary>Offers credential sources and masks pasted or typed keys inside the same popup.</summary>
    public async Task<FirstRunInput<string?>> ReadKeyAsync(bool configured, bool protectedStorage, CancellationToken ct)
    {
        Heading(1, "Connect");
        TerminalMenuChoice<CredentialChoice>[] choices = configured
            ?
            [
                new(CredentialChoice.VerifyExisting, text.Text("Oobe.VerifyExisting"), Tone: TerminalMenuTone.Positive),
                new(CredentialChoice.EnterKey, text.Text("Oobe.ReplaceKey")),
                new(CredentialChoice.Back, text.Text("Oobe.Back")),
                new(CredentialChoice.Exit, text.Text("Oobe.Exit"), Tone: TerminalMenuTone.Negative)
            ]
            :
            [
                new(CredentialChoice.EnterKey, text.Text("Oobe.EnterKey")),
                new(CredentialChoice.Back, text.Text("Oobe.Back")),
                new(CredentialChoice.Exit, text.Text("Oobe.Exit"), Tone: TerminalMenuTone.Negative)
            ];
        var choice = await ChooseAsync(1, "Connect", Details(Copy(configured ? "ExistingKey" : "KeyHelp"),
            Copy("Cost", TerminalTheme.Muted)), choices, ct).ConfigureAwait(false);

        switch (choice)
        {
            case CredentialChoice.Exit: return new(FirstRunAction.Exit, null);
            case CredentialChoice.Back: return new(FirstRunAction.Back, null);
            case CredentialChoice.VerifyExisting: return new(FirstRunAction.Next, null);
        }

        var storage = protectedStorage ? "Vault" : "SessionStorage";
        var key = await ReadTextAsync(1, "Connect", Details(Copy(storage, TerminalTheme.Muted),
                Link("Oobe.Portal", "https://platform.openai.com/api-keys"),
                Link("Oobe.Guide", "https://developers.openai.com/api/docs/quickstart#create-and-export-an-api-key")),
            text.Text("Oobe.KeyLabel").TrimEnd(' ', ':'), string.Empty, secret: true, ValidateKey, ct).ConfigureAwait(false);

        return string.IsNullOrWhiteSpace(key) ? new(FirstRunAction.Back, null) : new(FirstRunAction.Next, key.Trim());
    }

    /// <summary>Shows the verification state while the application checks the key.</summary>
    public async Task<ConnectionTestResult> VerifyConnectionAsync(Func<Task<ConnectionTestResult>> verify)
    {
        ArgumentNullException.ThrowIfNull(verify);
        if (!InOverlay) return await shell.RunWithStatusAsync(text.Text("Oobe.Verifying"), verify).ConfigureAwait(false);

        var timer = System.Diagnostics.Stopwatch.StartNew();
        Paint(1, "Connect", Copy("Verifying", TerminalTheme.Info));
        var verification = verify();
        while (!verification.IsCompleted)
        {
            if (await Task.WhenAny(verification, Task.Delay(500)).ConfigureAwait(false) == verification) break;
            Paint(1, "Connect", Details(Copy("Verifying", TerminalTheme.Info),
                new Text(timer.Elapsed.ToString(@"mm\:ss", System.Globalization.CultureInfo.InvariantCulture), Style.Parse(TerminalTheme.Muted))));
        }
        return await verification.ConfigureAwait(false);
    }

    /// <summary>Shows workflow results inside the popup or in ordinary scrollback.</summary>
    public void RenderWizardNotice(string message, bool error = false)
    {
        if (InOverlay)
        {
            _notice = (message, error);
            return;
        }
        if (error) shell.RenderWarning(message);
        else shell.RenderSuccess(message);
    }

    /// <summary>Offers retry, replacement, or exit after a sanitized verification error.</summary>
    public Task<FirstRunAction> ReadConnectionFailureAsync(string errorKey, CancellationToken ct)
    {
        Heading(1, "Connect");
        return ChooseAsync<FirstRunAction>(1, "Connect", Details(Copy(errorKey, TerminalTheme.Warning),
            Link("Oobe.Portal", "https://platform.openai.com/api-keys"),
            Link("Oobe.Billing", "https://platform.openai.com/settings/organization/billing/overview")),
        [
            new(FirstRunAction.Next, text.Text("Oobe.Retry"), Tone: TerminalMenuTone.Positive),
            new(FirstRunAction.Back, text.Text("Oobe.ReplaceKey")),
            new(FirstRunAction.Exit, text.Text("Oobe.Exit"), Tone: TerminalMenuTone.Negative)
        ], ct);
    }

    /// <summary>Collects draft preferences and requests explicit consent for learning and skills.</summary>
    public async Task<FirstRunInput<FirstRunPreferences>> ReadPreferencesAsync(string currentName, string assistantName,
        SettingsFeatureOverview overview, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(overview);
        Heading(2, "Personalize");
        var name = await ReadTextAsync(2, "Name", Copy("NameHelp"),
            text.Text("Oobe.NameLabel"), currentName, secret: false, ValidateName, ct).ConfigureAwait(false);
        name = PreferredNamePolicy.Normalize(name, redactor);
        var selectedAssistantName = await ReadTextAsync(2, "Name", Copy("AssistantNameHelp"),
            text.Text("Settings.AssistantName"), assistantName, secret: false, ValidateName, ct).ConfigureAwait(false);
        selectedAssistantName = PreferredNamePolicy.Normalize(selectedAssistantName, redactor);
        if (selectedAssistantName.Length == 0) selectedAssistantName = assistantName;

        var enabled = await YesNoAsync(2, "Memory", Details(Copy("MemoryHelp"), new Text(" "),
            Copy("HistoryNotice", TerminalTheme.Muted)),
            "EnableMemory", overview.Settings.Enabled, ct).ConfigureAwait(false);
        var capture = enabled && await YesNoAsync(2, "Memory", Copy("RecordingHelp"),
            "EnableRecording", false, ct).ConfigureAwait(false);

        if ((overview.Settings.Enabled && !enabled) || (overview.Settings.CaptureObservations && !capture))
        {
            if (!await YesNoAsync(2, "Memory", Copy("ClearLearning", TerminalTheme.Warning),
                "ConfirmClear", false, ct).ConfigureAwait(false))
            {
                return new(FirstRunAction.Back, new(name, selectedAssistantName, enabled, capture, false, []));
            }
        }

        var selectedSkills = Array.Empty<string>();
        if (enabled)
        {
            var available = overview.Skills.Where(item => item.Skill.Origin == "bundled"
                && item.Skill.UnavailableReason is null).ToArray();
            if (available.Length > 0 && await YesNoAsync(2, "SkillTitle", Copy("SkillHelp"),
                "EnableSkills", false, ct).ConfigureAwait(false))
            {
                selectedSkills = await SelectSkillsAsync(available, ct).ConfigureAwait(false);
            }
        }

        var confirmCommands = await ChooseAsync<bool>(2, "CommandMode", Copy("DirectNotice", TerminalTheme.Muted),
        [
            new(false, text.Text("Oobe.AutoCommands")),
            new(true, text.Text("Oobe.ManualCommands"))
        ], ct).ConfigureAwait(false);

        return new(FirstRunAction.Next, new(name, selectedAssistantName, enabled, capture, confirmCommands, selectedSkills));
    }

    /// <summary>Offers the optional shortcut as an unchecked item in the same popup.</summary>
    public async Task<bool> ChooseDesktopAsync(CancellationToken ct)
    {
        var label = text.Text("Home.Desktop");
        var choices = new[] { new TerminalMenuChoice<string>(label, label) };
        var detail = new Text(text.Text("Home.DesktopHelp"), Style.Parse(TerminalTheme.Muted));
        var selected = await ChooseManyAsync(3, "Ready", detail, choices, label,
            text.Text("Home.CheckboxHelp"), ct).ConfigureAwait(false);
        return selected.Count > 0;
    }

    /// <summary>Retains the verified setup summary until the final selection is made.</summary>
    public void RenderReady(string name, string guidePath) => _ready = (name, guidePath);

    /// <summary>Offers the practice command, destination, and PDF after setup.</summary>
    public Task<FirstRunDestination> ChooseDestinationAsync(bool openHome, CancellationToken ct)
    {
        var ready = _ready ?? throw new InvalidOperationException("Setup must be complete before choosing a destination.");
        var message = string.IsNullOrEmpty(ready.Name) ? text.Text("Oobe.Thanks") : text.Text("Oobe.ThanksName", ready.Name);
        Heading(3, "Ready");
        return ChooseAsync<FirstRunDestination>(3, "Ready", Details(new Text(message),
            Link("Guide.Title", new Uri(ready.GuidePath).AbsoluteUri), Copy("ChangeLater", TerminalTheme.Muted)),
        [
            new(FirstRunDestination.Practice, text.Text("Oobe.Practice"), Tone: TerminalMenuTone.Positive),
            new(openHome ? FirstRunDestination.Home : FirstRunDestination.Finish, text.Text(openHome ? "Oobe.OpenHome" : "Guide.Finish")),
            new(FirstRunDestination.Guide, text.Text("Guide.Open"))
        ], ct);
    }

    /// <summary>Renders one page and its common progress and connection status inside the Home overlay.</summary>
    private void Paint(int phase, string title, IRenderable body, string? question = null)
    {
        var painter = _painter ?? throw new InvalidOperationException("The setup overlay is closed.");
        var header = new List<IRenderable> { Progress(phase, painter.ContentWidth) };
        if (painter.ContentHeight >= 16)
            header.Add(new Text(" "));
        if (question is not null)
            header.Add(Copy(question, TerminalTheme.Accent));
        if (phase >= 2)
            header.Add(new FullscreenLine(Icon("✓", "+") + text.Text("Oobe.Connected"), Style.Parse($"bold {TerminalTheme.Success}")));
        if (_notice is { } notice && !string.Equals(notice.Text, text.Text("Oobe.Connected"), StringComparison.Ordinal))
            header.Add(new FullscreenLine(notice.Text, Style.Parse(notice.Error ? TerminalTheme.Warning : TerminalTheme.Success)));
        if (painter.ContentHeight >= 12)
            header.Add(new ThemeSeparator());
        painter.Paint(new WizardContent(header, body), text.Text("Oobe." + title));
    }

    /// <summary>Marks the current step and uses symbols to distinguish completed steps without color.</summary>
    private IRenderable Progress(int phase, int width)
    {
        string[] labels = [text.Text("Oobe.Language"), text.Text("Oobe.Connect"), text.Text("Oobe.Personalize")];
        var showLabels = labels.Sum(TerminalText.Width) + 24 <= width;
        var progress = new Paragraph();
        for (var index = 0; index < labels.Length; index++)
        {
            if (index != 0) progress.Append("  │  ", Style.Parse(TerminalTheme.Divider));
            var complete = index < phase;
            var mark = complete ? Icon("✓", "+") : $"{index + 1} ";
            var style = index == phase ? $"bold {TerminalTheme.SelectionForeground} on {TerminalTheme.SelectionBackground}"
                : complete ? $"bold {TerminalTheme.Success}" : TerminalTheme.Muted;
            progress.Append(" " + mark + (showLabels ? labels[index] + " " : ""), Style.Parse(style));
        }
        return progress;
    }

    /// <summary>Shows headings on the scrolling fallback where no overlay is available.</summary>
    private void Heading(int phase, string title)
    {
        if (InOverlay) return;
        console.WriteLine();
        console.Write(Progress(phase, console.Profile.Width));
        console.WriteLine();
        TerminalTheme.WriteRule(console, text.Text("Oobe." + title), TerminalTheme.Accent);
    }

    /// <summary>Runs a keyboard choice in the overlay or an ordinary menu on the fallback terminal.</summary>
    private async Task<T> ChooseAsync<T>(int phase, string title, IRenderable details,
        IReadOnlyList<TerminalMenuChoice<T>> choices, CancellationToken ct, string? question = null, bool actions = true)
    {
        if (_inputs is { } inputs)
            return inputs.Choose(details, choices, body => Paint(phase, title, body, question), ct, actions);
        console.Write(details);
        console.WriteLine();
        if (question is not null)
        {
            console.Write(Copy(question, TerminalTheme.Accent));
            console.WriteLine();
        }
        var selected = actions
            ? await TerminalChoiceMenu.SelectActionAsync(console, text, choices, ct).ConfigureAwait(false)
            : await TerminalChoiceMenu.SelectChoiceAsync(console, choices, ct).ConfigureAwait(false);
        console.WriteLine(selected.Label, Style.Parse(TerminalTheme.Muted));
        return selected.Value;
    }

    /// <summary>Presents the consent question while preserving the existing safe default.</summary>
    private Task<bool> YesNoAsync(int phase, string title, IRenderable details, string question, bool initial, CancellationToken ct)
        => ChooseAsync(phase, title, details, TerminalChoiceMenu.YesNo(text, initial), ct, question);

    /// <summary>Lists reviewed bundled skills and returns only the checked names.</summary>
    private async Task<string[]> SelectSkillsAsync(SettingsSkillState[] available, CancellationToken ct)
    {
        var choices = available.Select(item =>
        {
            var key = "Lab.SkillName." + item.Skill.Name;
            var localized = text.Text(key);
            return new TerminalMenuChoice<SettingsSkillState>(item,
                Icon(item.Skill.Icon, "*") + (localized == key ? item.Skill.Name : localized), item.Skill.Name);
        }).ToArray();
        var selected = await ChooseManyAsync(2, "SkillTitle", Copy("SkillHelp"), choices, text.Text("Oobe.SkillsPrompt"),
            text.Text("Oobe.SkillsInstructions"), ct).ConfigureAwait(false);
        return selected.Select(item => item.Skill.Name).ToArray();
    }

    /// <summary>Shows optional choices as checkboxes without assuming consent.</summary>
    private async Task<IReadOnlyList<T>> ChooseManyAsync<T>(int phase, string title, IRenderable details,
        IReadOnlyList<TerminalMenuChoice<T>> choices, string prompt, string instructions, CancellationToken ct)
    {
        if (_inputs is { } inputs)
            return inputs.ChooseMany(Details(details, new Text(prompt)),
                choices, body => Paint(phase, title, body), ct);

        console.Write(details);
        console.WriteLine();
        return await TerminalChoiceMenu.SelectManyAsync(console, choices, ct, prompt, instructions).ConfigureAwait(false);
    }

    /// <summary>Collects one field through the modal editor or the ordinary terminal prompt.</summary>
    private async Task<string> ReadTextAsync(int phase, string title, IRenderable details, string label, string currentValue,
        bool secret, Func<string, ValidationResult> validate, CancellationToken ct)
    {
        if (_inputs is { } inputs)
            return inputs.ReadText(details, label, currentValue,
                secret, validate, body => Paint(phase, title, body), ct);

        console.Write(details);
        console.WriteLine();
        var prompt = new TextPrompt<string>(Markup.Escape(label) + ": ").AllowEmpty().Validate(validate);
        if (secret) prompt.Secret('•');
        else if (currentValue.Length != 0) prompt.DefaultValue(currentValue);
        return await prompt.ShowAsync(console, ct).ConfigureAwait(false);
    }

    /// <summary>Checks only the key shape before the separate connection verification.</summary>
    private ValidationResult ValidateKey(string value) =>
        string.IsNullOrWhiteSpace(value) || (!value.Contains('*') && OpenAiKeyPolicy.IsPlausible(value.Trim()))
            ? ValidationResult.Success() : ValidationResult.Error(text.Text("Oobe.InvalidKey"));

    /// <summary>Validates a name without placing rejected content into terminal output.</summary>
    private ValidationResult ValidateName(string value)
    {
        try { PreferredNamePolicy.Normalize(value, redactor); return ValidationResult.Success(); }
        catch (ArgumentException) { return ValidationResult.Error(text.Text("Setup.PreferredNameInvalid")); }
    }

    /// <summary>Collects paragraphs into an accessible vertical sequence.</summary>
    private static Rows Details(params IRenderable[] rows) => new(rows);

    /// <summary>Creates a localized paragraph with the requested semantic tone.</summary>
    private Text Copy(string key, string? color = null) =>
        new(text.Text("Oobe." + key), Style.Parse(color ?? TerminalTheme.Primary));

    /// <summary>Uses the shared icon and spacing policy.</summary>
    private string Icon(string emoji, string fallback) => TerminalTheme.IconPrefix(shell.Options, emoji, fallback);

    /// <summary>Provides first-run policy links before the provider connection is started.</summary>
    private Rows WelcomeLinks() => Details(Link("Oobe.Privacy", "https://umbertogiacobbi.biz/privacy/"),
        Link("Oobe.Terms", "https://umbertogiacobbi.biz/terms/"));

    /// <summary>Builds a labeled terminal hyperlink without exposing credentials.</summary>
    private Markup Link(string key, string url) =>
        new($"[underline {TerminalTheme.Info} link={url}]{Markup.Escape(text.Text(key))}[/]");

    private enum LanguageChoice { Keep, Change, Exit }
    private enum CredentialChoice { VerifyExisting, EnterKey, Back, Exit }

    /// <summary>Reserves the progress lines before sizing the editor, choices, and other page controls.</summary>
    private sealed class WizardContent(IReadOnlyList<IRenderable> header, IRenderable body) : IRenderable
    {
        /// <summary>Uses the complete width provided by the modal.</summary>
        public Measurement Measure(RenderOptions options, int maxWidth) => new(1, maxWidth);

        /// <summary>Keeps the editable part and its shortcuts inside the remaining rows.</summary>
        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        {
            var height = options.Height ?? options.ConsoleSize.Height;
            var budget = Math.Max(0, height - 4);
            var headerRows = 0;
            foreach (var item in header)
            {
                foreach (var line in Segment.SplitLines(item.Render(options with { Height = budget }, maxWidth)))
                {
                    if (headerRows >= budget) break;
                    foreach (var segment in line) yield return segment;
                    yield return Segment.LineBreak;
                    headerRows++;
                }
                if (headerRows >= budget) break;
            }
            foreach (var segment in body.Render(options with { Height = Math.Max(1, height - headerRows) }, maxWidth))
                yield return segment;
        }
    }

    /// <summary>Restores the terminal exactly once when the wizard leaves its scope.</summary>
    private sealed class WizardScope(Action restore) : IDisposable
    {
        private Action? _restore = restore;

        /// <summary>Restores the screen and releases the wizard's session state.</summary>
        public void Dispose() => Interlocked.Exchange(ref _restore, null)?.Invoke();
    }
}
