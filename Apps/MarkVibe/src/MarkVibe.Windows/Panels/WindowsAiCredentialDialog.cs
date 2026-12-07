/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native API credential verification dialog; 2026-12-04
 * Modified with AI: OpenAI Codex; show the shared connection result after a verified key; 2026-12-04
 * Human guidance: connect the assistant through a dedicated popup before opening the chat
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Verifies the selected native API connection before returning it to the assistant.</summary>
internal static class WindowsAiCredentialDialog
{
    /// <summary>Returns the verified provider after dismissal, or null when the dialog closes before verification succeeds.</summary>
    public static async Task<string?> ShowAsync(XamlRoot root, string provider,
        AiConnectionService connections, CancellationToken lifetime)
    {
        if (lifetime.IsCancellationRequested)
        {
            return null;
        }

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var providers = new ComboBox
        {
            Header = T("AI provider"), ItemsSource = new[] { "OpenAI", "OpenRouter" },
            SelectedIndex = provider == AiProviders.OpenRouter ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var key = new WindowsApiKeyEditor(T("API key"), "AssistantCredentialKey",
            showHeader: true, emptyPlaceholder: T("Paste your API key"));
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var progress = new ProgressBar { Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(providers, T("AI provider"));
        AutomationProperties.SetAutomationId(providers, "AssistantCredentialProvider");
        AutomationProperties.SetAutomationId(status, "AssistantCredentialResult");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAccessibilityView(progress, AccessibilityView.Raw);

        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(providers);
        content.Children.Add(key);
        content.Children.Add(status);
        content.Children.Add(progress);
        var scroll = WindowsDialogs.Scroll(content);
        var dialog = WindowsOpenAiTestDialog.CreateDialog(root, scroll, CurrentProvider(), "AssistantCredentialDialog");
        dialog.PrimaryButtonText = T("Verify and connect");
        dialog.DefaultButton = ContentDialogButton.None;
        WindowsDialogs.HighlightAction(dialog, ContentDialogButton.Primary);

        var connection = connections.ApiKeyStatus(CurrentProvider());
        var dismissed = false;
        var checking = false;
        string? verifiedProvider = null;
        Task? verification = null;

        providers.SelectionChanged += (_, _) =>
        {
            if (providers.SelectedIndex >= 0)
            {
                var selected = CurrentProvider();
                connection = connections.ApiKeyStatus(selected);
                WindowsOpenAiTestDialog.SetProviderTitle(dialog, selected);
                key.Clear();
                ShowLocalStatus();
                UpdateControls();
            }
        };
        key.CandidateChanged += UpdateControls;
        key.SubmitRequested += StartVerification;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            // A pending native button deferral blocks Close. Cancel the native action before starting the request.
            args.Cancel = true;
            StartVerification();
        };
        dialog.Closing += (_, _) => Dismiss();

        ShowLocalStatus();
        UpdateControls();
        using var closing = lifetime.Register(() => dialog.DispatcherQueue.TryEnqueue(dialog.Hide));
        try
        {
            await WindowsDialogs.ShowScrollableAsync(dialog, scroll, WindowsOpenAiTestDialog.DialogWidth);
        }
        finally
        {
            Dismiss();
            if (verification != null)
            {
                await verification;
            }
        }
        return lifetime.IsCancellationRequested ? null : verifiedProvider;

        /// <summary>Maps the visible selector to a native API provider.</summary>
        string CurrentProvider() => providers.SelectedIndex == 1 ? AiProviders.OpenRouter : AiProviders.ApiKey;

        /// <summary>Shows saved-key availability without reading or displaying the credential.</summary>
        void ShowLocalStatus() => ShowStatus(connection.Configured ? "Key saved" : connection.Available ? "" : connection.Message);

        /// <summary>Publishes safe, localized verification feedback in the dialog body.</summary>
        void ShowStatus(string message)
        {
            status.Text = message.Length == 0 ? "" : T(message);
            status.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>Keeps Close available while preventing duplicate verification and field changes in flight.</summary>
        void UpdateControls()
        {
            if (dismissed)
            {
                return;
            }

            var canEdit = !checking && verifiedProvider == null;
            providers.IsEnabled = canEdit;
            key.IsEnabled = canEdit && connection.Available;
            key.ShowSavedKey(connection.Configured || verifiedProvider != null);
            dialog.IsPrimaryButtonEnabled = key.IsEnabled && (connection.Configured || key.HasCandidate);
            progress.IsIndeterminate = checking;
            progress.Visibility = checking ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Starts only an explicit verification and retains its task until the dialog has shut down.</summary>
        void StartVerification()
        {
            if (!dismissed && !operation.IsCancellationRequested && dialog.IsPrimaryButtonEnabled)
            {
                verification = VerifyAsync();
            }
        }

        /// <summary>Uses the native credential service and accepts a response only while this dialog owns it.</summary>
        async Task VerifyAsync()
        {
            var selected = CurrentProvider();
            var candidate = key.ReadCandidate();
            checking = true;
            ShowStatus("Testing connection…");
            UpdateControls();
            try
            {
                var result = await connections.TestAsync(selected, candidate, operation.Token);
                if (dismissed || operation.IsCancellationRequested)
                {
                    return;
                }
                if (result.Passed)
                {
                    WindowsOpenAiTestDialog.PresentSuccess(dialog, scroll, selected, result, "AiCredentialProbe");
                    verifiedProvider = selected;
                    key.Clear();
                }
                else
                {
                    ShowStatus(result.Message);
                }
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested)
            {
                // The dialog closed before the provider completed verification.
            }
            catch (Exception)
            {
                if (!dismissed && !operation.IsCancellationRequested)
                {
                    ShowStatus("The connection test could not be completed.");
                }
            }
            finally
            {
                checking = false;
                UpdateControls();
            }
        }

        /// <summary>Closes the acceptance window and clears masked input before handing control back to the shell.</summary>
        void Dismiss()
        {
            if (dismissed)
            {
                return;
            }
            dismissed = true;
            key.Clear();
            operation.Cancel();
        }
    }
}
