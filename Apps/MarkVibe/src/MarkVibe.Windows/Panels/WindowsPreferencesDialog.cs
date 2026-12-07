/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native window, reader and AI connection preferences
 * Human guidance: apply preferences through the application model and keep credentials in native services
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Supplies the name and typeface to both presenters of a native font picker.</summary>
[WinRT.GeneratedBindableCustomProperty]
public sealed partial class FontPreview(string label, FontFamily family)
{
    public string Label { get; } = label;
    public FontFamily Family { get; } = family;

    /// <summary>Exposes the readable label to controls that request the item's text.</summary>
    public override string ToString() => Label;
}

/// <summary>Projects the active Win2D graph colors into a native palette choice with a readable name.</summary>
[WinRT.GeneratedBindableCustomProperty]
public sealed partial class MapPalettePreview
{
    /// <summary>Uses the same palette colors that the current graph will use.</summary>
    internal MapPalettePreview(string label, WindowsMapPalette palette)
    {
        Label = label;
        Accent = new SolidColorBrush(palette.Accent);
        Incoming = new SolidColorBrush(palette.IncomingColor);
        Outgoing = new SolidColorBrush(palette.OutgoingColor);
        Selection = new SolidColorBrush(palette.SelectedBackground);
        Canvas = new SolidColorBrush(palette.Canvas);
    }

    public string Label { get; }
    public Brush Accent { get; }
    public Brush Incoming { get; }
    public Brush Outgoing { get; }
    public Brush Selection { get; }
    public Brush Canvas { get; }

    /// <summary>Exposes the semantic palette name to native selection and accessibility.</summary>
    public override string ToString() => Label;
}

/// <summary>Presents global preferences and folder-specific reader appearance without owning persistence.</summary>
internal static class WindowsPreferencesDialog
{
    private const double SettingsWidth = 760;
    private const double AiSettingsWidth = 640;
    private const double SettingsBodyHeight = 440;
    private const double SettingsChromeHeight = 216;

    /// <summary>Represents one localized display choice with a fixed value from the managed preference contract.</summary>
    private sealed record Choice(string Id, string Label);

    private static readonly Choice[] Languages =
    [
        new("system", "System language"), new("en", "English"), new("it", "Italiano"), new("fr", "Français"),
        new("vi", "Tiếng Việt"), new("zh-CN", "简体中文"), new("yue-HK", "廣東話"), new("id", "Bahasa Indonesia"),
        new("ko", "한국어"), new("ja", "日本語")
    ];

    /// <summary>Shows the native settings dialog and invokes only managed preference and connection callbacks.</summary>
    public static async Task ShowAsync(XamlRoot root, Preferences preferences, Func<Preferences, Task> apply,
        AiConnectionService connections, DesktopOptions options, MarkdownFileAssociations associations,
        CancellationToken lifetime, bool openAiCategory = false)
    {
        using var dialogLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var form = new Form(preferences, apply, dialogLifetime.Token);
        var appearancePage = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        form.Choice(appearancePage, "Application appearance", [new("system", "System"), new("light", "Light"), new("dark", "Dark")],
            value => value.Appearance, (value, next) => value with { Appearance = next });
        form.Choice(appearancePage, "Map colors", GraphThemeCatalog.Options.Select(theme => new Choice(theme.Id, theme.Label)),
            value => value.GraphPalette, (value, next) => value with { GraphPalette = next }, previewPalette: true);
        form.Check(appearancePage, "Acrylic map surfaces", value => value.Acrylic, (value, next) => value with { Acrylic = next });
        form.Choice(appearancePage, "Application language", Languages, value => value.Language, (value, next) => value with { Language = next });

        var fonts = InstalledFonts();
        form.Choice(appearancePage, "UI font", fonts, value => value.UiFont, (value, next) => value with { UiFont = next }, previewFont: true);
        form.Choice(appearancePage, "Graph font", fonts, value => value.GraphFont, (value, next) => value with { GraphFont = next }, previewFont: true);
        AddDocumentFont(appearancePage, form, fonts);

        var workspaceDetails = new StackPanel { Spacing = 14, Margin = new Thickness(0, 14, 0, 0) };
        var workspace = Section(workspaceDetails, "Workspace");
        form.Check(workspace, "Show source as plain text", value => value.SimpleSource, (value, next) => value with { SimpleSource = next },
            "Read and copy Markdown without syntax highlighting. Turn this off to see headings and other Markdown elements in color.");
        form.Check(workspace, "Reopen the last document", value => value.RememberLastDocument, (value, next) => value with { RememberLastDocument = next },
            "When you start MarkVibe, it opens the last folder and document and returns to your reading position.");
        AddFileAssociations(workspaceDetails, associations);

        var documentPage = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        form.Choice(documentPage, "Document presentation", [new("technical", "Technical documentation"), new("editorial", "Editorial reading"), new("compact", "Compact reading")],
            value => value.DocumentStyle, (value, next) => value with { DocumentStyle = next });
        form.Check(documentPage, "Recognize Markdown paths", value => value.RecognizeMarkdownPaths,
            (value, next) => value with { RecognizeMarkdownPaths = next },
            "Use Ctrl+click to open a Markdown path written as inline code.");
        form.Choice(documentPage, "Reading zoom", Enumerable.Range(8, 8).Select(step => new Choice((step * 10).ToString(System.Globalization.CultureInfo.InvariantCulture), (step * 10) + "%"))
            .Append(new Choice(preferences.Zoom.ToString(System.Globalization.CultureInfo.InvariantCulture), preferences.Zoom + "%")).DistinctBy(choice => choice.Id),
            value => value.Zoom.ToString(System.Globalization.CultureInfo.InvariantCulture),
            (value, next) => value with { Zoom = int.Parse(next, System.Globalization.CultureInfo.InvariantCulture) });
        AddReaderChoices(documentPage, form);
        documentPage.Children.Add(workspaceDetails);
        var providers = new StackPanel { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Stretch };

        var appearanceTab = SettingsCategory("Appearance", "SettingsAppearanceTab");
        var documentTab = SettingsCategory("Document", "SettingsDocumentTab");
        var aiTab = SettingsCategory("AI", "SettingsAiTab");
        var categories = new SelectorBar();
        AutomationProperties.SetAutomationId(categories, "SettingsCategorySelector");
        AutomationProperties.SetName(categories, T("Settings"));
        categories.Items.Add(appearanceTab);
        categories.Items.Add(documentTab);
        categories.Items.Add(aiTab);
        var previousCategory = openAiCategory ? aiTab : appearanceTab;
        categories.SelectedItem = previousCategory;

        form.Status.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(form.Status, AutomationLiveSetting.Polite);

        var appearanceForm = WindowsSettingsFormRow.Center(appearancePage);
        var documentForm = WindowsSettingsFormRow.Center(documentPage);
        var providerForm = WindowsSettingsFormRow.Center(providers);
        var scroll = WindowsDialogs.Scroll(openAiCategory ? providerForm : appearanceForm);
        scroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        scroll.Padding = new Thickness(6, 0, 6, 0);
        var body = new Grid();
        var categoryFrame = new WindowsSegmentedSelector
        {
            Selector = categories, EqualSegments = true,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10)
        };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.Children.Add(categoryFrame);
        Grid.SetRow(scroll, 1);
        body.Children.Add(scroll);
        Grid.SetRow(form.Status, 2);
        body.Children.Add(form.Status);
        var dialog = Dialog(root, "Settings", body);
        dialog.Resources["ContentDialogMaxWidth"] = SettingsWidth;
        WindowsDialogs.ApplyResourceOverrides(dialog, "SettingsDialogLayoutResources");
        dialog.PrimaryButtonText = T("Reset preferences");
        WindowsDialogs.HighlightAction(dialog, ContentDialogButton.Close);
        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            form.Reset();
        };
        Func<Task<bool>>? openAiTest = null;
        double? reopenOffset = null;
        var (refreshProviderStatus, recordOpenAiResult) = AddProviderChoices(providers, form, connections, options.SmokeTest, dialogLifetime.Token, candidate =>
        {
            reopenOffset = scroll.VerticalOffset;
            openAiTest = () => WindowsOpenAiTestDialog.ShowAsync(root, candidate, connections, lifetime);
            dialog.Hide();
        });
        categories.SelectionChanged += async (_, _) =>
        {
            if (categories.SelectedItem is not { } next)
            {
                return;
            }
            var previousFocus = previousCategory.FocusState;
            previousCategory = next;
            var page = next == aiTab ? providerForm : next == documentTab ? documentForm : appearanceForm;
            if (ReferenceEquals(scroll.Content, page))
            {
                return;
            }

            scroll.ChangeView(null, 0, null, disableAnimation: true);
            scroll.Content = page;
            Arrange(root);
            if (previousFocus != FocusState.Unfocused && next.FocusState == FocusState.Unfocused)
            {
                next.Focus(previousFocus);
            }
            WindowsUiFont.ApplyTo(page);
            if (next == aiTab)
            {
                await refreshProviderStatus();
            }
        };
        var refreshOnOpen = openAiCategory;
        dialog.Opened += async (_, _) =>
        {
            if (reopenOffset is double offset)
            {
                scroll.ChangeView(null, offset, null, disableAnimation: true);
                reopenOffset = null;
            }
            if (refreshOnOpen)
            {
                refreshOnOpen = false;
                await refreshProviderStatus();
            }
        };

        /// <summary>Sizes only the settings dialog content and preserves control instances when the layout changes.</summary>
        void Arrange(XamlRoot sender)
        {
            var aiSelected = categories.SelectedItem == aiTab;
            var dialogWidth = aiSelected ? AiSettingsWidth : SettingsWidth;
            var viewport = WindowsDialogs.MeasureViewport(sender, dialogWidth, chromeHeight: SettingsChromeHeight,
                maximumHeight: SettingsBodyHeight);
            body.Width = viewport.ContentWidth;
            // Keep the dialog height steady across categories and leave the remaining space to the scrollable form.
            body.Height = viewport.ContentHeight;
            dialog.DefaultButton = aiSelected ? ContentDialogButton.None : ContentDialogButton.Close;
            categoryFrame.Width = Math.Min(420, body.Width);
        }

        dialog.Closing += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            await form.Saved;
            deferral.Complete();
        };
        using var closing = WindowsDialogs.DismissOnCancellation(dialog, lifetime);
        try
        {
            using var resize = WindowsDialogs.TrackResize(root, Arrange);
            while (!lifetime.IsCancellationRequested)
            {
                await WindowsDialogs.ShowAsync(dialog);
                if (openAiTest == null)
                {
                    break;
                }

                var test = openAiTest;
                openAiTest = null;
                recordOpenAiResult(await test());
                await refreshProviderStatus();
            }
        }
        finally
        {
            dialogLifetime.Cancel();
        }
    }

    /// <summary>Creates a named native category item with a centered label.</summary>
    private static SelectorBarItem SettingsCategory(string label, string automationId)
    {
        var item = new SelectorBarItem { Text = T(label), FontSize = (double)Application.Current.Resources["UiTextSize15"] };
        AutomationProperties.SetAutomationId(item, automationId);
        return item;
    }

    /// <summary>Edits reader appearance for one folder and offers an explicit return to the global values.</summary>
    public static async Task ShowReaderAsync(XamlRoot root, Preferences preferences, bool hasFolderAppearance,
        Func<ReaderAppearance?, Task> apply, CancellationToken lifetime)
    {
        using var dialogLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var form = new Form(preferences, value => apply(ReaderAppearance.From(value)), dialogLifetime.Token);
        var panel = new StackPanel { Margin = new Thickness(6, 0, 6, 0) };
        panel.Children.Add(Text("These reading settings apply only to this folder."));
        panel.Children.Add(form.Status);
        AutomationProperties.SetLiveSetting(form.Status, AutomationLiveSetting.Polite);
        AddReaderChoices(panel, form);
        AddDocumentFont(panel, form, InstalledFonts());
        var scroll = WindowsDialogs.Scroll(WindowsSettingsFormRow.Center(panel));
        scroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var dialog = Dialog(root, "Folder appearance", scroll);
        dialog.SecondaryButtonText = T("Use global settings");
        dialog.IsSecondaryButtonEnabled = hasFolderAppearance;
        form.Changed += () => dialog.IsSecondaryButtonEnabled = true;
        dialog.SecondaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                await form.Saved;
                await apply(null);
            }
            catch (Exception)
            {
                form.ShowSaveError();
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        dialog.Closing += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            await form.Saved;
            dialogLifetime.Cancel();
            deferral.Complete();
        };
        using var closing = WindowsDialogs.DismissOnCancellation(dialog, lifetime);
        lifetime.ThrowIfCancellationRequested();
        await WindowsDialogs.ShowScrollableAsync(dialog, scroll, 548);
    }

    /// <summary>Shares the independent code and document theme choices between global and folder settings.</summary>
    private static void AddReaderChoices(Panel panel, Form form)
    {
        form.Choice(panel, "Light document theme", ThemeChoices(ReaderThemes.Documents("light")), value => value.LightDocumentTheme,
            (value, next) => value with { LightDocumentTheme = next });
        form.Choice(panel, "Dark document theme", ThemeChoices(ReaderThemes.Documents("dark")), value => value.DarkDocumentTheme,
            (value, next) => value with { DarkDocumentTheme = next });
        form.Choice(panel, "Light code theme", ThemeChoices(ReaderThemes.Code("light")), value => value.LightCodeTheme,
            (value, next) => value with { LightCodeTheme = next });
        form.Choice(panel, "Dark code theme", ThemeChoices(ReaderThemes.Code("dark")), value => value.DarkCodeTheme,
            (value, next) => value with { DarkCodeTheme = next });
        form.Check(panel, "Underline hyperlinks", value => value.UnderlineLinks, (value, next) => value with { UnderlineLinks = next });
    }

    /// <summary>Exposes installed document typefaces and an explicit return to the active theme typography.</summary>
    private static void AddDocumentFont(Panel panel, Form form, Choice[] fonts)
    {
        var documentFonts = fonts.Select(font => font.Id == "system" ? font with { Label = "Theme font" } : font);
        form.Choice(panel, "Document font", documentFonts, value => value.DocumentFont, (value, next) => value with { DocumentFont = next }, previewFont: true);
    }

    /// <summary>Shows native file-association status and opens Windows Default apps on explicit activation.</summary>
    private static void AddFileAssociations(Panel panel, MarkdownFileAssociations associations)
    {
        var initial = associations.GetStatus();
        if (!initial.CanConfigure)
        {
            return;
        }

        var status = Text(Associations(initial), "FormWrappingNoteStyle");
        var action = new Button { Content = T("Use MarkVibe for Markdown files") };
        WindowsControlHints.SetDescription(action, T("Choose MarkVibe in Windows Default apps"));
        action.Click += (_, _) =>
        {
            try
            {
                associations.OpenSettings();
            }
            catch (Exception)
            {
                status.Text = T("Default-app setup could not be opened. Open Windows Settings > Apps > Default apps and select MarkVibe.");
            }
        };
        var refresh = new Button { Content = T("Refresh") };
        WindowsControlHints.SetDescription(refresh, T("Refresh the Markdown file association status."));
        refresh.Click += (_, _) => status.Text = T(Associations(associations.GetStatus()));
        var actions = new NativeWrapPanel { HorizontalAlignment = HorizontalAlignment.Left };
        actions.Children.Add(action);
        actions.Children.Add(refresh);
        var section = Section(panel, "MARKDOWN FILES");
        section.Children.Add(WindowsSettingsFormRow.Create(status, actions));
    }

    /// <summary>Formats Windows-reported defaults for the two Markdown extensions.</summary>
    private static string Associations(FileAssociationStatus status) =>
        $"{WindowsSettingsFormRow.Caption(".md")} {AssociationValue(status.MdDefault)}     " +
        $"{WindowsSettingsFormRow.Caption(".markdown")} {AssociationValue(status.MarkdownDefault)}";

    /// <summary>Distinguishes a different default app from an unavailable Windows query.</summary>
    private static string AssociationValue(bool? value) => value == true ? T("MarkVibe") : value == false ? T("Another app") : T("Unavailable");

    /// <summary>Creates provider verification rows and activates a newly verified alternate key during onboarding.</summary>
    private static (Func<Task> Refresh, Action<bool> RecordOpenAiResult) AddProviderChoices(
        Panel panel, Form form, AiConnectionService connections, bool smoke,
        CancellationToken lifetime, Action<string?> openAiTest)
    {
        Choice[] providerChoices =
        [
            new(AiProviders.ApiKey, "OpenAI API key"),
            new(AiProviders.OpenRouter, "OpenRouter"),
            new(AiProviders.CodexCli, "Codex CLI")
        ];
        var users = form.Choice(panel, "AI provider", providerChoices,
            value => value.AiProvider, (value, next) => value with { AiProvider = next }, connectionField: true);
        AutomationProperties.SetAutomationId(users, "AiSettingsProviderSelector");
        var key = new WindowsApiKeyEditor(T("OpenAI API key"), "AiSettingsOpenAiKey");
        AddSettingRow(panel, "OpenAI API key", key, connectionField: true);

        var openAiRow = new WindowsConnectionStatusRow(T("Test OpenAI key"), "OpenAiTestButton",
            T("Send a short test message to OpenAI."), "OpenAiSettingsStatus", actionEnabled: !smoke);
        var openAiStatus = openAiRow.Status;
        var testOpenAi = openAiRow.ActionButton;
        panel.Children.Add(openAiRow);
        var refreshOpenRouter = AddOpenRouterChoices(panel, connections, smoke, lifetime, () => form.Value.AiProvider,
            previous => ActivateVerifiedKeyProvider(AiProviders.OpenRouter, previous));

        var codexRow = new WindowsConnectionStatusRow(T("Check connection"), "CodexTestButton",
            T("Test the local Codex CLI connection."), "CodexSettingsStatus", actionEnabled: !smoke, caption: T("Codex CLI"));
        var codexStatus = codexRow.Status;
        var testCodex = codexRow.ActionButton;
        panel.Children.Add(codexRow);

        var generation = 0;
        var activeProvider = form.Value.AiProvider;
        CancellationTokenSource? pending = null;
        AiConnectionStatus? savedKey = null;
        var openAiVerified = false;
        string? selectionBeforeOpenAiVerification = null;

        /// <summary>Uses the verified provider if the selected API provider still has no saved key.</summary>
        void ActivateVerifiedKeyProvider(string verifiedProvider, string selectedBeforeVerification)
        {
            if (lifetime.IsCancellationRequested || form.Value.AiProvider != selectedBeforeVerification ||
                selectedBeforeVerification == verifiedProvider || selectedBeforeVerification == AiProviders.CodexCli ||
                connections.ApiKeyStatus(selectedBeforeVerification).Configured)
            {
                return;
            }
            users.SelectedIndex = Array.FindIndex(providerChoices, choice => choice.Id == verifiedProvider);
        }

        /// <summary>Shows a success mark only for a completed test, never for a locally saved key.</summary>
        void PresentOpenAiStatus()
        {
            if (smoke || savedKey is not { } status)
            {
                return;
            }
            var verified = openAiVerified && !key.HasInput;
            openAiRow.ShowVerificationMark(verified);
            var label = verified ? "Connection succeeded" : status.Configured ? "Key saved"
                : status.Available ? "Not configured" : "Unavailable";
            ShowOpenAiCaption(label, verified ? "Connection succeeded" : status.Message);
            key.ShowSavedKey(status.Configured);
        }

        /// <summary>Updates the concise OpenAI caption without merging provider help into its accessible name.</summary>
        void ShowOpenAiCaption(string label, string detail)
        {
            WindowsSettingsFormRow.SetCaption(openAiStatus, T(label));
            var explanation = T(detail);
            ToolTipService.SetToolTip(openAiStatus, explanation);
            AutomationProperties.SetHelpText(openAiStatus, explanation);
        }

        /// <summary>Projects the verification modal's result without starting a second request.</summary>
        void RecordOpenAiResult(bool verified)
        {
            openAiVerified = verified;
            if (verified && selectionBeforeOpenAiVerification is { } previous)
            {
                ActivateVerifiedKeyProvider(AiProviders.ApiKey, previous);
            }
            selectionBeforeOpenAiVerification = null;
            PresentOpenAiStatus();
        }

        key.CandidateChanged += () =>
        {
            if (key.HasInput)
            {
                openAiVerified = false;
            }
            PresentOpenAiStatus();
        };
        testOpenAi.Click += (_, _) =>
        {
            var candidate = key.ReadCandidate();
            selectionBeforeOpenAiVerification = form.Value.AiProvider;
            key.Clear();
            openAiTest(candidate);
        };

        /// <summary>Refreshes local configuration when the page or selected provider changes.</summary>
        async Task RefreshAsync()
        {
            var id = ++generation;
            pending?.Cancel();
            var provider = form.Value.AiProvider;
            if (provider != activeProvider)
            {
                activeProvider = provider;
                key.Clear();
            }
            testCodex.IsEnabled = !smoke;
            if (smoke)
            {
                key.IsEnabled = false;
                ShowOpenAiCaption("Unavailable", "AI connections are unavailable in this application mode.");
                return;
            }
            try
            {
                lifetime.ThrowIfCancellationRequested();
                savedKey = connections.ApiKeyStatus(AiProviders.ApiKey);
                testOpenAi.IsEnabled = key.IsEnabled = savedKey.Available;
                PresentOpenAiStatus();
                refreshOpenRouter();
                if (provider != AiProviders.CodexCli)
                {
                    codexStatus.Visibility = Visibility.Collapsed;
                    return;
                }
                codexStatus.Visibility = Visibility.Visible;
                codexStatus.Text = T("Checking status…");
                var result = await connections.StatusAsync(AiProviders.CodexCli, lifetime);
                if (id == generation && !lifetime.IsCancellationRequested)
                {
                    codexStatus.Text = T(result.Message);
                    testCodex.IsEnabled = result.Available;
                }
            }
            catch (OperationCanceledException)
            {
                // Status lookups do not outlive the dialog or provider choice.
            }
            catch (Exception)
            {
                if (id == generation && !lifetime.IsCancellationRequested)
                {
                    if (provider == AiProviders.CodexCli)
                    {
                        codexStatus.Visibility = Visibility.Visible;
                        codexStatus.Text = T("AI connection status is unavailable.");
                    }
                    else
                    {
                        openAiRow.ShowVerificationMark(false);
                        ShowOpenAiCaption("Unavailable", "AI connection status is unavailable.");
                    }
                }
            }
        }

        users.SelectionChanged += async (_, _) => await RefreshAsync();
        testCodex.Click += async (_, _) =>
        {
            var id = ++generation;
            testCodex.IsEnabled = false;
            testOpenAi.IsEnabled = false;
            codexStatus.Visibility = Visibility.Visible;
            codexStatus.Text = T("Testing connection…");
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            pending = cancellation;
            try
            {
                var result = await connections.TestAsync(AiProviders.CodexCli, null, cancellation.Token);
                if (id == generation && !cancellation.IsCancellationRequested)
                {
                    codexStatus.Text = T(result.Message);
                }
            }
            catch (OperationCanceledException)
            {
                // Closing the dialog or changing provider cancels credential validation.
            }
            catch (Exception)
            {
                if (id == generation && !cancellation.IsCancellationRequested)
                {
                    codexStatus.Text = T("The connection test could not be completed.");
                }
            }
            finally
            {
                if (ReferenceEquals(pending, cancellation))
                {
                    pending = null;
                }
                if (id == generation && !cancellation.IsCancellationRequested)
                {
                    testCodex.IsEnabled = true;
                    testOpenAi.IsEnabled = savedKey?.Available == true;
                }
            }
        };
        return (RefreshAsync, RecordOpenAiResult);
    }

    /// <summary>Collects a masked OpenRouter candidate and shows only locally scoped or verified status.</summary>
    private static Action AddOpenRouterChoices(Panel panel, AiConnectionService connections, bool smoke,
        CancellationToken lifetime, Func<string> selectedProvider, Action<string> activateVerifiedProvider)
    {
        var key = new WindowsApiKeyEditor(T("OpenRouter API key"), "AiSettingsOpenRouterKey") { IsEnabled = !smoke };
        AddSettingRow(panel, "OpenRouter API key", key, connectionField: true);
        var row = new WindowsConnectionStatusRow(T("Verify OpenRouter key"), "OpenRouterTestButton",
            T("Verify the key with OpenRouter."), "OpenRouterSettingsStatus", actionEnabled: !smoke);
        panel.Children.Add(row);
        var verifying = false;
        var verified = false;
        string? error = null;

        /// <summary>Displays the pending operation, latest verification outcome or current local key state.</summary>
        void Refresh()
        {
            if (lifetime.IsCancellationRequested)
            {
                return;
            }
            var status = smoke ? null : connections.ApiKeyStatus(AiProviders.OpenRouter);
            var available = status?.Available == true;
            var configured = status?.Configured == true;
            var label = verifying ? "Testing connection…" : error ?? (verified ? "Connection succeeded"
                : configured ? "Key saved" : available ? "Not configured" : "Unavailable");
            WindowsSettingsFormRow.SetCaption(row.Status, T(label));
            var detail = T(verified || verifying || error != null ? label : status?.Message
                ?? "AI connections are unavailable in this application mode.");
            ToolTipService.SetToolTip(row.Status, detail);
            AutomationProperties.SetHelpText(row.Status, detail);
            row.ShowVerificationMark(verified);
            key.ShowSavedKey(configured);
            key.IsEnabled = row.ActionButton.IsEnabled = available && !verifying;
        }

        key.CandidateChanged += () =>
        {
            if (key.HasInput)
            {
                verified = false;
                error = null;
                Refresh();
            }
        };
        row.ActionButton.Click += async (_, _) =>
        {
            if (verifying || lifetime.IsCancellationRequested)
            {
                return;
            }
            var candidate = key.ReadCandidate();
            var previousProvider = selectedProvider();
            key.Clear();
            verified = false;
            error = null;
            verifying = true;
            Refresh();
            try
            {
                var result = await connections.TestAsync(AiProviders.OpenRouter, candidate, lifetime);
                verified = result.Passed;
                error = result.Passed ? null : result.Message;
                if (result.Passed)
                {
                    activateVerifiedProvider(previousProvider);
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                // Closing Settings ends this explicit verification.
            }
            catch (Exception)
            {
                error = "The connection test could not be completed.";
            }
            finally
            {
                verifying = false;
                Refresh();
            }
        };
        return Refresh;
    }

    /// <summary>Creates the native dialog with its standard close action.</summary>
    private static ContentDialog Dialog(XamlRoot root, string title, FrameworkElement content)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Content = content,
            CloseButtonText = T("Close"),
            DefaultButton = ContentDialogButton.Close
        };
        WindowsDialogs.SetTitle(dialog, T(title));
        return dialog;
    }

    /// <summary>Adds a flat settings section without a nested scroll surface.</summary>
    private static StackPanel Section(Panel parent, string title)
    {
        var section = new StackPanel();
        var heading = Heading(title);
        heading.Margin = new Thickness(0, 0, 0, 6);
        section.Children.Add(heading);
        parent.Children.Add(section);
        return section;
    }

    /// <summary>Marks the section label as a heading for assistive technology.</summary>
    private static TextBlock Heading(string title)
    {
        var heading = Text(title, "FormSectionHeadingStyle");
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        return heading;
    }

    /// <summary>Lists the application font catalog entries actually present on this Windows system.</summary>
    private static Choice[] InstalledFonts()
    {
        try
        {
            return UiFontCatalog.Installed(CanvasTextFormat.GetSystemFontFamilies()).Select(font => new Choice(font.Id, font.Label)).ToArray();
        }
        catch (Exception)
        {
            return [new("system", "System default")];
        }
    }

    /// <summary>Maps authoritative theme catalog choices to translated native controls.</summary>
    private static IEnumerable<Choice> ThemeChoices(IEnumerable<ReaderThemeChoice> themes) => themes.Select(theme => new Choice(theme.Id, theme.Label));

    /// <summary>Builds a translated caption or live status with visible wrapping.</summary>
    private static TextBlock Text(string value, string style = "FormWrappingTextStyle") => new()
    {
        Text = T(value), Style = (Style)Application.Current.Resources[style]
    };

    /// <summary>Places a label and its native setting on a single divided row without nesting a scroll area.</summary>
    private static Border AddSettingRow(Panel panel, string label, FrameworkElement control, bool connectionField = false)
    {
        var caption = Text(label);
        WindowsSettingsFormRow.SetCaption(caption, caption.Text);
        AutomationProperties.SetAccessibilityView(caption, AccessibilityView.Raw);
        var row = WindowsSettingsFormRow.Create(caption, control, compact: connectionField);
        panel.Children.Add(row);
        return row;
    }

    /// <summary>Projects one ephemeral dialog draft and delegates serialized persistence to the owning model.</summary>
    private sealed class Form(Preferences current, Func<Preferences, Task> apply, CancellationToken lifetime)
    {
        private readonly List<Action<Preferences>> _setters = [];
        private bool _updating;

        public Preferences Value { get; private set; } = current;
        public TextBlock Status { get; } = new()
        {
            Style = (Style)Application.Current.Resources["FormWrappingNoteStyle"],
            Visibility = Visibility.Collapsed
        };
        public Task Saved { get; private set; } = Task.CompletedTask;
        public event Action? Changed;

        /// <summary>Builds a labelled selector bound to a managed preference value.</summary>
        public ComboBox Choice(Panel panel, string label, IEnumerable<Choice> choices, Func<Preferences, string> read,
            Func<Preferences, string, Preferences> replace, bool previewFont = false, bool previewPalette = false,
            bool connectionField = false)
        {
            var options = choices.ToArray();
            var control = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(control, T(label));
            if (previewFont)
            {
                control.ItemTemplate = (DataTemplate)Application.Current.Resources["FontPreviewTemplate"];
                control.ItemsSource = options.Select(option => new FontPreview(T(option.Label), option.Id == "system"
                    ? new FontFamily("XamlAutoFontFamily") : new FontFamily(option.Id))).ToArray();
            }
            else if (previewPalette)
            {
                control.ItemTemplate = (DataTemplate)Application.Current.Resources["MapPalettePreviewTemplate"];
                SetPalettePreviews(control, options);
            }
            else
            {
                control.ItemsSource = options.Select(option => T(option.Label)).ToArray();
            }
            /// <summary>Reads the current selected identifier without firing a write during initialization or reset.</summary>
            void Set(Preferences value)
            {
                var id = read(value);
                control.SelectedIndex = Math.Max(0, Array.FindIndex(options, option => option.Id == id));
            }
            Set(Value);
            control.SelectionChanged += (_, _) =>
            {
                var index = control.SelectedIndex;
                if (index >= 0 && index < options.Length)
                {
                    Change(replace(Value, options[index].Id));
                }
            };
            _setters.Add(Set);
            AddSettingRow(panel, label, control, connectionField);
            return control;
        }

        /// <summary>Refreshes the swatches for the actual system-resolved light or dark application theme.</summary>
        private void SetPalettePreviews(ComboBox control, Choice[] options)
        {
            ElementTheme? presented = null;

            /// <summary>Recreates theme-specific brushes while retaining the palette selection without writing it.</summary>
            void Apply(FrameworkElement sender, object args)
            {
                var theme = sender.ActualTheme;
                if (presented == theme)
                {
                    return;
                }
                presented = theme;
                var selected = control.SelectedIndex;
                var updating = _updating;
                _updating = true;
                try
                {
                    control.ItemsSource = options.Select(option => new MapPalettePreview(T(option.Label),
                        WindowsMapPalette.Resolve(option.Id, dark: theme == ElementTheme.Dark))).ToArray();
                    control.SelectedIndex = selected;
                }
                finally
                {
                    _updating = updating;
                }
            }

            Apply(control, EventArgs.Empty);
            control.ActualThemeChanged += Apply;
        }

        /// <summary>Builds a native toggle for a boolean model setting.</summary>
        public void Check(Panel panel, string label, Func<Preferences, bool> read, Func<Preferences, bool, Preferences> replace,
            string? description = null)
        {
            var control = new ToggleSwitch
            {
                IsOn = read(Value), OnContent = "", OffContent = "", MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            AutomationProperties.SetName(control, T(label));
            if (description != null)
            {
                var detail = T(description);
                ToolTipService.SetToolTip(control, detail);
                AutomationProperties.SetHelpText(control, detail);
            }
            control.Toggled += (_, _) => Change(replace(Value, control.IsOn));
            _setters.Add(value => control.IsOn = read(value));
            AddSettingRow(panel, label, control);
        }

        /// <summary>Restores the single managed default snapshot and refreshes its control projections.</summary>
        public void Reset()
        {
            Change(new Preferences());
            _updating = true;
            try
            {
                foreach (var setter in _setters)
                {
                    setter(Value);
                }
            }
            finally
            {
                _updating = false;
            }
        }

        /// <summary>Queues the latest value without letting a slower save restore earlier selections.</summary>
        private void Change(Preferences next)
        {
            next = next.Validated();
            if (_updating || lifetime.IsCancellationRequested || next == Value)
            {
                return;
            }
            Value = next;
            Saved = SaveAsync(Saved, next);
            Changed?.Invoke();
        }

        /// <summary>Serializes writes and skips snapshots superseded before their save begins.</summary>
        private async Task SaveAsync(Task previous, Preferences next)
        {
            await previous;
            if (lifetime.IsCancellationRequested || next != Value)
            {
                return;
            }
            try
            {
                await apply(next);
                if (next == Value && !lifetime.IsCancellationRequested)
                {
                    Status.Visibility = Visibility.Collapsed;
                    Status.Text = string.Empty;
                }
            }
            catch (Exception)
            {
                if (next == Value && !lifetime.IsCancellationRequested)
                {
                    ShowSaveError();
                }
            }
        }

        /// <summary>Exposes the live status only when a preference write needs attention.</summary>
        public void ShowSaveError()
        {
            Status.Visibility = Visibility.Visible;
            Status.Text = T("Preferences could not be saved. Try again.");
        }
    }
}
