/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; standalone native assistant message composer
 * Human guidance: keep the composer separate from context statistics and session state
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Displays the assistant's editable prompt and its send or cancel action.</summary>
internal sealed class WindowsAiComposer : UserControl
{
    private readonly TextBox _prompt = new()
    {
        Style = (Style)Application.Current.Resources["AssistantPromptStyle"],
        MaxLength = MarkdownAi.PromptCharacters
    };
    private readonly Button _send = new() { Style = (Style)Application.Current.Resources["AssistantSendStyle"] };
    private readonly bool _decorative;
    private string _presentedPrompt = "";
    private bool _busy;

    /// <summary>Reports edits to the draft for projection by the owner.</summary>
    internal event Action<string>? PromptChanged;

    /// <summary>Requests the current send or cancel action from the owner.</summary>
    internal event Action? SubmitRequested;

    /// <summary>Indicates whether the prompt currently accepts editing.</summary>
    internal bool CanEdit => _prompt.IsEnabled;

    /// <summary>Creates the native composer or its inaccessible placeholder for the credentials gate.</summary>
    internal WindowsAiComposer(bool decorative = false)
    {
        _decorative = decorative;
        IsTabStop = false;
        IsHitTestVisible = !decorative;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(_prompt);
        Grid.SetColumn(_send, 1);
        row.Children.Add(_send);
        Content = row;

        _prompt.IsEnabled = false;
        _send.IsEnabled = false;
        if (decorative)
        {
            _prompt.IsTabStop = false;
            _send.IsTabStop = false;
            AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
            AutomationProperties.SetAccessibilityView(_prompt, AccessibilityView.Raw);
            AutomationProperties.SetAccessibilityView(_send, AccessibilityView.Raw);
        }
        else
        {
            AutomationProperties.SetAutomationId(_prompt, "AssistantPrompt");
            AutomationProperties.SetAutomationId(_send, "AssistantSendButton");
            _prompt.TextChanged += (_, _) => ReportPromptEdit();
            _send.Click += (_, _) => SubmitRequested?.Invoke();
        }

        UpdateLabels();
    }

    /// <summary>Projects the draft and action state without echoing a programmatic text update.</summary>
    internal void Update(string prompt, bool canEdit, bool canSend, bool busy)
    {
        if (_decorative)
        {
            return;
        }

        _busy = busy;
        _presentedPrompt = prompt;
        _prompt.IsEnabled = canEdit && !busy;
        _send.IsEnabled = busy || canSend;
        UpdateActionLabel();
        if (_prompt.Text != prompt)
        {
            _prompt.Text = prompt;
        }
    }

    /// <summary>Restores focus to the editable input and optionally places the caret after a suggested prompt.</summary>
    internal void FocusPrompt(bool moveCaretToEnd = false)
    {
        if (!CanEdit)
        {
            return;
        }

        _prompt.Focus(FocusState.Programmatic);
        if (moveCaretToEnd)
        {
            _prompt.Select(_prompt.Text.Length, 0);
        }
    }

    /// <summary>Refreshes the localized visual and accessible control labels.</summary>
    internal void UpdateLabels()
    {
        _prompt.PlaceholderText = T("Write a message…");
        if (!_decorative)
        {
            AutomationProperties.SetName(_prompt, T("Current request"));
        }

        UpdateActionLabel();
    }

    /// <summary>Forwards a user edit while suppressing changes already represented by the owner.</summary>
    private void ReportPromptEdit()
    {
        var text = _prompt.Text;
        if (!CanEdit || text == _presentedPrompt)
        {
            return;
        }

        _presentedPrompt = text;
        PromptChanged?.Invoke(text);
    }

    /// <summary>Uses the same localized action for the visible button, keyboard tooltip and automation.</summary>
    private void UpdateActionLabel()
    {
        var label = T(_busy ? "Cancel" : "Send");
        if (Equals(_send.Content, label))
        {
            return;
        }

        _send.Content = label;
        if (!_decorative)
        {
            AutomationProperties.SetName(_send, label);
            ToolTipService.SetToolTip(_send, label);
        }
    }
}
