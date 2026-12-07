/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; reusable native conversation transcript
 * Human guidance: keep conversation and proposal state in the assistant model
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Displays the assistant transcript and routes active-reply actions without owning the session.</summary>
internal sealed partial class WindowsAiTranscript : UserControl
{
    private readonly TextBlock _noDocument = Text();
    private readonly WindowsAiWelcome _welcome = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = Text("AssistantNoteStyle");
    private readonly ProgressRing _waiting = new() { Width = 16, Height = 16, Visibility = Visibility.Collapsed };
    private readonly StackPanel _history = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly TextBlock _latestPrompt = Text("AssistantUserTextStyle");
    private readonly TextBlock _response = Text();
    private readonly ContentControl _promptBubble = new() { Style = StyleFor("AssistantUserMessageStyle"), Visibility = Visibility.Collapsed };
    private readonly ContentControl _responseBubble = new() { Style = StyleFor("AssistantResponseStyle"), Visibility = Visibility.Collapsed };
    private readonly Button _preview = new() { Style = StyleFor("AssistantReplyActionStyle") };
    private readonly Button _apply = new() { Style = StyleFor("AssistantApplyStyle") };
    private readonly Button _dismissResponse = new() { Style = StyleFor("AssistantReplyActionStyle") };
    private readonly ScrollViewer _chatScroll;
    private IReadOnlyList<MarkdownAiTurn> _presentedHistory = [];
    private int _presentedTurnCount;
    private bool _busy;
    private bool _hasPreview;
    private bool _endScrollQueued;

    /// <summary>Hosts the shell's rendered preview within the newest response.</summary>
    public ContentControl PreviewHost { get; } = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Visibility = Visibility.Collapsed,
        IsTabStop = false
    };

    /// <summary>Requests loading an example prompt into the composer.</summary>
    public event Action<string>? PromptRequested;

    /// <summary>Requests applying the active proposal.</summary>
    public event Action? ApplyRequested;

    /// <summary>Requests dismissing the active response.</summary>
    public event Action? DismissRequested;

    /// <summary>Requests showing the active proposal's preview.</summary>
    public event Action? PreviewRequested;

    /// <summary>Requests releasing a preview whose proposal is no longer active.</summary>
    public event Action? PreviewInvalidated;

    /// <summary>Assembles a transcript with a stable scroll surface and preview host.</summary>
    public WindowsAiTranscript()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAutomationId(_preview, "AssistantPreviewButton");
        AutomationProperties.SetAutomationId(_apply, "AssistantApplyButton");
        AutomationProperties.SetAutomationId(_dismissResponse, "AssistantDismissResponseButton");
        AutomationProperties.SetAutomationId(_response, "AssistantResponseSummary");
        AutomationProperties.SetAutomationId(_noDocument, "AssistantNoDocumentMessage");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_response, AutomationLiveSetting.Polite);
        AutomationProperties.SetAccessibilityView(_waiting, AccessibilityView.Raw);
        _chatScroll = WindowsDialogs.Scroll(Conversation());
        _chatScroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Content = _chatScroll;

        _welcome.PromptRequested += prompt => PromptRequested?.Invoke(prompt);
        _apply.Click += (_, _) => ApplyRequested?.Invoke();
        _dismissResponse.Click += (_, _) => DismissRequested?.Invoke();
        _preview.Click += (_, _) => PreviewRequested?.Invoke();
        PreviewHost.RegisterPropertyChangedCallback(ContentControl.ContentProperty, (_, _) => UpdatePreviewCommand());
    }

    /// <summary>Refreshes localized captions and lets the next snapshot refresh historical message names.</summary>
    public void UpdateLabels()
    {
        _welcome.UpdateLabels();
        SetButtonLabel(_preview, "Preview", "Document preview");
        SetButtonLabel(_apply, "Apply changes");
        _presentedHistory = [];
    }

    /// <summary>Projects a session snapshot while keeping the preview host mounted in the same response view.</summary>
    public void Update(WindowsAiSnapshot state)
    {
        _busy = state.Busy;
        _hasPreview = state.Preview != null && state.PendingPrompt == null && !state.NeedsCredentials;
        if (!_hasPreview && PreviewHost.Content != null)
        {
            PreviewInvalidated?.Invoke();
        }
        if (state.NeedsCredentials)
        {
            return;
        }

        _noDocument.Visibility = Visible(!state.HasTarget);
        _noDocument.Text = state.HasTarget ? "" : T(state.Target);
        DrawConversation(state);
        _apply.Visibility = Visible(state.CanApply);
        _dismissResponse.IsEnabled = !state.Busy;
        SetButtonLabel(_dismissResponse, state.CanApply ? "Discard" : "Close");
        UpdatePreviewCommand();
    }

    /// <summary>Builds a flat transcript with a dedicated action row for the active response.</summary>
    private StackPanel Conversation()
    {
        var body = new StackPanel { Spacing = 10, Padding = new Thickness(0, 10, 2, 8) };
        body.Children.Add(_noDocument);
        body.Children.Add(_welcome);
        body.Children.Add(_history);
        _latestPrompt.IsTextSelectionEnabled = true;
        _promptBubble.Content = _latestPrompt;
        body.Children.Add(_promptBubble);
        _response.IsTextSelectionEnabled = true;
        var responseContent = new StackPanel { Spacing = 8 };
        responseContent.Children.Add(_response);
        responseContent.Children.Add(Actions(_preview, _apply, _dismissResponse));
        responseContent.Children.Add(PreviewHost);
        _responseBubble.Content = responseContent;
        body.Children.Add(_responseBubble);
        body.Children.Add(Actions(_waiting, _status));
        return body;
    }

    /// <summary>Reuses historical rows while typing and keeps document actions on the newest response only.</summary>
    private void DrawConversation(WindowsAiSnapshot state)
    {
        _welcome.Visibility = Visible(state.HasTarget && !state.Busy && !state.NeedsCredentials &&
            state.PendingPrompt == null && state.History.Count == 0);
        var active = state.PendingPrompt == null && state.Result != null && state.History.Count > 0 ? state.History[^1] : null;
        var count = state.History.Count - (active == null ? 0 : 1);
        var turnsChanged = count != _presentedTurnCount || !_presentedHistory.SequenceEqual(state.History);
        if (turnsChanged)
        {
            _history.Children.Clear();
            for (var index = 0; index < count; index++)
            {
                var turn = state.History[index];
                _history.Children.Add(PastMessage(turn.Prompt, user: true));
                _history.Children.Add(PastMessage(turn.Kind == "review" ? turn.Markdown : turn.Summary, user: false));
            }
            _presentedTurnCount = count;
            _presentedHistory = state.History;
            _history.Visibility = Visible(count > 0);
        }

        var prompt = state.PendingPrompt ?? active?.Prompt ?? "";
        var promptChanged = prompt != _latestPrompt.Text;
        _latestPrompt.Text = prompt;
        AutomationProperties.SetName(_latestPrompt, T("Your message") + " · " + prompt);
        _promptBubble.Visibility = Visible(prompt.Length > 0);
        _response.Text = active == null ? "" : active.Kind == "review" ? active.Markdown : active.Summary;
        _responseBubble.Visibility = Visible(active != null);

        _status.Text = T(state.Status);
        _status.Visibility = Visible(_status.Text.Length > 0 && _status.Text != _response.Text &&
            state.Status != "AI connection ready.");
        _waiting.Visibility = Visible(state.Busy || state.Checking);
        _waiting.IsActive = state.Busy || state.Checking;
        if (turnsChanged || promptChanged)
        {
            QueueScrollToLatest();
        }
    }

    /// <summary>Scrolls after the new turn is laid out and preserves the scroll position during composition.</summary>
    private void QueueScrollToLatest()
    {
        if (_endScrollQueued)
        {
            return;
        }
        _endScrollQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _endScrollQueued = false;
            if (IsLoaded)
            {
                _chatScroll.ChangeView(null, _chatScroll.ScrollableHeight, null, disableAnimation: true);
            }
        });
    }

    /// <summary>Offers a reopen command while the proposal preview is closed.</summary>
    private void UpdatePreviewCommand()
    {
        _preview.Visibility = Visible(_hasPreview && PreviewHost.Content == null);
        _preview.IsEnabled = !_busy;
    }

    /// <summary>Creates a selectable transcript message using its author's layout.</summary>
    private static FrameworkElement PastMessage(string message, bool user)
    {
        var label = Text(user ? "AssistantUserTextStyle" : "AssistantBodyStyle");
        label.Text = message;
        label.IsTextSelectionEnabled = true;
        WindowsUiFont.ApplyTo(label);
        if (user)
        {
            AutomationProperties.SetName(label, T("Your message") + " · " + message);
            return new ContentControl { Style = StyleFor("AssistantUserMessageStyle"), Content = label };
        }
        return label;
    }

    /// <summary>Wraps related commands so every action stays reachable on a narrow pane.</summary>
    private static NativeWrapPanel Actions(params UIElement[] controls)
    {
        var panel = new NativeWrapPanel { Spacing = 6 };
        foreach (var control in controls)
        {
            panel.Children.Add(control);
        }
        return panel;
    }

    /// <summary>Sets the visible command and its accessible name and tooltip.</summary>
    private static void SetButtonLabel(Button button, string key, string? description = null)
    {
        var text = T(key);
        var name = description == null ? text : T(description);
        if (Equals(button.Content, text) && AutomationProperties.GetName(button) == name)
        {
            return;
        }
        button.Content = text;
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
    }

    /// <summary>Creates a native label using the corresponding shared typography.</summary>
    private static TextBlock Text(string style = "AssistantBodyStyle") => new() { Style = StyleFor(style) };

    /// <summary>Resolves the named assistant style registered with the application.</summary>
    private static Style StyleFor(string key) => (Style)Application.Current.Resources[key];

    /// <summary>Projects model visibility to a native element.</summary>
    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
}
