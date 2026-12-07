/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native OpenAI connection test transcript
 * Modified with AI: OpenAI Codex; share the approved connection result with credential entry; 2026-12-04
 * Human guidance: center the connection result and put the real exchange behind a disclosure
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Shows one explicit connection check, its actual message and its plain-text reply.</summary>
internal static class WindowsOpenAiTestDialog
{
    internal const double DialogWidth = 560;

    /// <summary>Runs one bounded request and returns whether a validated reply was shown before dismissal.</summary>
    public static async Task<bool> ShowAsync(XamlRoot root, string? candidate, AiConnectionService connections,
        CancellationToken lifetime)
    {
        lifetime.ThrowIfCancellationRequested();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var prompt = T(OpenAiKeyRules.DiagnosticPrompt);
        var title = ResultTitle("Testing connection…");
        var status = ResultMessage("");
        status.Visibility = Visibility.Collapsed;
        var progress = new ProgressBar { IsIndeterminate = true, MaxWidth = 160, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAccessibilityView(progress, AccessibilityView.Raw);
        var checking = Hero();
        checking.Children.Add(title);
        checking.Children.Add(status);
        checking.Children.Add(progress);

        var content = new StackPanel();
        content.Children.Add(checking);
        content.Children.Add(Details("OpenAI", prompt, reply: null, automationPrefix: "OpenAiProbe"));

        var scroll = WindowsDialogs.Scroll(content);
        var dialog = CreateDialog(root, scroll, AiProviders.ApiKey, "OpenAiConnectionDialog");
        var succeeded = false;
        Task? request = null;
        dialog.Opened += (_, _) => request = RunTestAsync();
        dialog.Closing += (_, _) => operation.Cancel();
        using var closing = lifetime.Register(() => dialog.DispatcherQueue.TryEnqueue(dialog.Hide));
        try
        {
            await WindowsDialogs.ShowScrollableAsync(dialog, scroll, DialogWidth);
        }
        finally
        {
            operation.Cancel();
            if (request != null) { await request; }
        }

        return succeeded;

        /// <summary>Shows the returned reply in the shared success presentation or a sanitized failure.</summary>
        async Task RunTestAsync()
        {
            try
            {
                var result = await connections.TestAsync(AiProviders.ApiKey, candidate, operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                if (result.Passed)
                {
                    PresentSuccess(dialog, scroll, AiProviders.ApiKey, result, "OpenAiProbe");
                    succeeded = true;
                }
                else
                {
                    ShowFailure(result.Message);
                }
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
            catch (Exception)
            {
                ShowFailure("The connection test could not be completed.");
            }
            finally
            {
                progress.IsIndeterminate = false;
                progress.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>Shows a sanitized diagnostic beneath the localized failure heading.</summary>
        void ShowFailure(string message)
        {
            status.Text = T(message);
            status.Visibility = Visibility.Visible;
            title.Text = T("Connection failed");
        }
    }

    /// <summary>Creates the same native Focus popup shell for connection checks and credential entry.</summary>
    internal static ContentDialog CreateDialog(XamlRoot root, ScrollViewer scroll, string provider, string automationId)
    {
        scroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var dialog = new ContentDialog
        {
            XamlRoot = root, Content = scroll,
            CornerRadius = new CornerRadius(13),
            CloseButtonText = T("Close"), DefaultButton = ContentDialogButton.Close
        };
        WindowsDialogs.ApplyResourceOverrides(dialog, "DialogWithoutSeparatorResources");
        SetProviderTitle(dialog, provider);
        AutomationProperties.SetAutomationId(dialog, automationId);
        return dialog;
    }

    /// <summary>Names the provider being verified in the native dialog title and accessibility tree.</summary>
    internal static void SetProviderTitle(ContentDialog dialog, string provider)
    {
        WindowsDialogs.SetTitle(dialog, T(provider == AiProviders.OpenRouter ? "Verify OpenRouter key" : "Test OpenAI key"));
        if (dialog.Title is WindowsPanelHeader header && dialog.Content is ScrollViewer scroll)
        {
            header.SetBinding(FrameworkElement.WidthProperty, new Binding { Source = scroll, Path = new PropertyPath("Width") });
            WindowsUiFont.ApplyTo(header);
        }
    }

    /// <summary>Replaces the live dialog body with the approved result and its collapsed verification details.</summary>
    internal static void PresentSuccess(ContentDialog dialog, ScrollViewer scroll, string provider,
        AiConnectionTestResult success, string automationPrefix)
    {
        var providerName = provider == AiProviders.OpenRouter ? "OpenRouter" : "OpenAI";
        var reply = success.DiagnosticReply ?? T(success.Message);
        var resources = Application.Current.Resources;
        var badge = new Border
        {
            Style = (Style)resources["DialogSuccessBadgeStyle"],
            Child = new FontIcon { Glyph = "\uE73E", Style = (Style)resources["DialogSuccessGlyphStyle"] }
        };
        AutomationProperties.SetAccessibilityView(badge, AccessibilityView.Raw);

        var heading = ResultTitle("Connection succeeded");
        AutomationProperties.SetAutomationId(heading, automationPrefix + "Success");
        var message = ResultMessage(reply);
        AutomationProperties.SetAutomationId(message, automationPrefix + "ResultMessage");
        var hero = Hero();
        hero.Children.Add(badge);
        hero.Children.Add(heading);
        hero.Children.Add(message);

        var body = new StackPanel();
        body.Children.Add(hero);
        body.Children.Add(Details(providerName, success.DiagnosticPrompt, reply, automationPrefix));
        scroll.Content = body;
        WindowsUiFont.ApplyTo(body);

        dialog.IsPrimaryButtonEnabled = false;
        dialog.PrimaryButtonText = "";
        dialog.DefaultButton = ContentDialogButton.None;
        dialog.DispatcherQueue.TryEnqueue(() => ConfigureSuccessClose(dialog));
    }

    /// <summary>Sets the native Close affordance and focus after the dialog updates its command row.</summary>
    private static bool ConfigureSuccessClose(DependencyObject root)
    {
        if (root is Button { Name: "CloseButton", Parent: Grid { Name: "CommandSpace" } commands } close)
        {
            var padding = commands.Padding;
            commands.Padding = new Thickness(padding.Left, 0, padding.Right, padding.Bottom);
            close.Style = (Style)Application.Current.Resources["FocusDialogSuccessCloseButtonStyle"];
            close.ClearValue(FrameworkElement.MinWidthProperty);
            close.ClearValue(Control.PaddingProperty);
            close.IsTabStop = true;
            AutomationProperties.SetAutomationId(close, "AiConnectionSuccessClose");
            close.Focus(FocusState.Programmatic);
            return true;
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (ConfigureSuccessClose(VisualTreeHelper.GetChild(root, index)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Creates the centered visual group used by both connection states.</summary>
    private static StackPanel Hero() => new() { Spacing = 10, Margin = new Thickness(0, 16, 0, 32) };

    /// <summary>Creates the accessible status heading shared by verification stages.</summary>
    private static TextBlock ResultTitle(string key)
    {
        var title = new TextBlock
        {
            Text = T(key), Style = (Style)Application.Current.Resources["DialogResultTitleStyle"]
        };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
        return title;
    }

    /// <summary>Formats the literal reply or localized failure as selectable centered text.</summary>
    private static TextBlock ResultMessage(string text) => new()
    {
        Text = text, Style = (Style)Application.Current.Resources["DialogResultMessageStyle"],
        IsTextSelectionEnabled = true
    };

    /// <summary>Builds the keyboard-accessible disclosure for the actual messages exchanged during the probe.</summary>
    private static Border Details(string provider, string? prompt, string? reply, string automationPrefix)
    {
        var resources = Application.Current.Resources;
        var label = T("Verification details");
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = (double)resources["UiIconSize12"] };
        AutomationProperties.SetAccessibilityView(chevron, AccessibilityView.Raw);
        var caption = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.Children.Add(chevron);
        Grid.SetColumn(caption, 1);
        header.Children.Add(caption);
        var toggle = new ToggleButton { Content = header, Style = (Style)resources["DialogDetailsToggleStyle"] };
        AutomationProperties.SetName(toggle, label);
        AutomationProperties.SetAutomationId(toggle, automationPrefix + "Details");

        var transcript = new StackPanel
        {
            Spacing = 10, Margin = new Thickness(12, 0, 12, 12), Visibility = Visibility.Collapsed
        };
        if (!string.IsNullOrWhiteSpace(prompt))
        {
            transcript.Children.Add(Speaker("MarkVibe", Message(prompt), app: true));
        }
        if (!string.IsNullOrWhiteSpace(reply))
        {
            var response = Message(reply);
            response.IsTextSelectionEnabled = true;
            AutomationProperties.SetAutomationId(response, automationPrefix + "Reply");
            transcript.Children.Add(Speaker(provider, response, app: false));
        }
        toggle.Checked += UpdateDisclosure;
        toggle.Unchecked += UpdateDisclosure;

        var details = new StackPanel();
        details.Children.Add(toggle);
        details.Children.Add(transcript);
        return new Border { Child = details, Style = (Style)resources["DialogDetailsFrameStyle"] };

        /// <summary>Keeps the chevron and visible transcript synchronized with the native toggle state.</summary>
        void UpdateDisclosure(object sender, RoutedEventArgs args)
        {
            var expanded = toggle.IsChecked == true;
            chevron.Glyph = expanded ? "\uE70D" : "\uE76C";
            transcript.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>Groups each speaker with its message using a compact native transcript row.</summary>
    private static Grid Speaker(string name, TextBlock message, bool app)
    {
        var resources = Application.Current.Resources;
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        FrameworkElement glyph = app
            ? new Image
            {
                Width = 24, Height = 24,
                Source = new SvgImageSource(new Uri("ms-appx:///app/favicon.svg"))
            }
            : new FontIcon { Glyph = "\uE8BD", FontSize = (double)resources["UiIconSize17"] };
        var avatar = new Border
        {
            Child = glyph, Padding = new Thickness(5), CornerRadius = new CornerRadius(7),
            Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Top,
            Background = (Brush)resources["FocusModeGroupBrush"]
        };
        AutomationProperties.SetAccessibilityView(avatar, AccessibilityView.Raw);
        row.Children.Add(avatar);
        var label = new TextBlock { Text = name, Style = (Style)resources["ConnectionTranscriptSpeakerStyle"] };
        AutomationProperties.SetHeadingLevel(label, AutomationHeadingLevel.Level2);
        var copy = new StackPanel { Spacing = 3 };
        copy.Children.Add(label);
        copy.Children.Add(message);
        Grid.SetColumn(copy, 1);
        row.Children.Add(copy);
        return row;
    }

    /// <summary>Wraps transcript copy using the current application font and native foreground.</summary>
    private static TextBlock Message(string text) => new()
    {
        Text = text, Style = (Style)Application.Current.Resources["FormWrappingTextStyle"]
    };
}
