/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared masked credential input for native dialogs
 * Human guidance: share the API key editor while preserving verification and dismissal behavior
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace MarkVibe.Windows;

/// <summary>Edits a candidate API key in a native password field. The host owns verification and persistence.</summary>
internal sealed class WindowsApiKeyEditor : UserControl
{
    private readonly PasswordBox _field = new()
    {
        MaxLength = 4096,
        PasswordRevealMode = PasswordRevealMode.Hidden,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly string _emptyPlaceholder;

    /// <summary>Signals that the candidate changed without disclosing its value in the event.</summary>
    internal event Action? CandidateChanged;

    /// <summary>Requests verification on Enter when the hosting dialog uses this shortcut.</summary>
    internal event Action? SubmitRequested;

    /// <summary>Indicates any edited input, including spaces that invalidate a prior verification mark.</summary>
    internal bool HasInput => _field.Password.Length != 0;

    /// <summary>Indicates whether the user has entered a nonblank candidate for verification.</summary>
    internal bool HasCandidate => !string.IsNullOrWhiteSpace(_field.Password);

    /// <summary>Uses the native editor as the keyboard and automation target, with optional in-field labeling.</summary>
    internal WindowsApiKeyEditor(string localizedLabel, string automationId, bool showHeader = false, string emptyPlaceholder = "")
    {
        IsTabStop = false;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _emptyPlaceholder = emptyPlaceholder;
        if (showHeader)
        {
            _field.Header = localizedLabel;
        }
        AutomationProperties.SetName(_field, localizedLabel);
        AutomationProperties.SetAutomationId(_field, automationId);
        _field.PasswordChanged += (_, _) => CandidateChanged?.Invoke();
        _field.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter && SubmitRequested is { } submit)
            {
                args.Handled = true;
                submit();
            }
        };
        ShowSavedKey(false);
        Content = _field;
    }

    /// <summary>Shows a fixed mask for a stored key without copying that key into the editor.</summary>
    internal void ShowSavedKey(bool configured) => _field.PlaceholderText = configured ? "••••••••••••••" : _emptyPlaceholder;

    /// <summary>Returns the trimmed candidate for an explicit request, or null to use the existing key.</summary>
    internal string? ReadCandidate()
    {
        var candidate = _field.Password.Trim();
        return candidate.Length == 0 ? null : candidate;
    }

    /// <summary>Removes the typed credential after submission, provider changes or dialog dismissal.</summary>
    internal void Clear() => _field.Password = string.Empty;
}
