/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared AI connection status presentation
 * Human guidance: reuse native controls and preserve each provider's verification behavior
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace MarkVibe.Windows;

/// <summary>Pairs an accessible connection status with its native verification action.</summary>
internal sealed class WindowsConnectionStatusRow : UserControl
{
    private readonly Border? _verifiedMark;

    /// <summary>Gets the live status updated by the provider workflow.</summary>
    internal TextBlock Status { get; }

    /// <summary>Gets the native action button wired by the provider workflow.</summary>
    internal Button ActionButton { get; }

    /// <summary>Creates an inline status with a verification mark or a fixed caption with secondary status.</summary>
    internal WindowsConnectionStatusRow(string actionLabel, string actionId, string actionDescription,
        string statusId, bool actionEnabled, string? caption = null)
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;

        var resources = Application.Current.Resources;
        Status = new TextBlock
        {
            Style = (Style)resources[caption == null ? "FormWrappingTextStyle" : "FormWrappingNoteStyle"]
        };
        AutomationProperties.SetAutomationId(Status, statusId);
        AutomationProperties.SetLiveSetting(Status, AutomationLiveSetting.Polite);

        ActionButton = new Button
        {
            Content = new TextBlock { Text = actionLabel, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
            IsEnabled = actionEnabled,
            Style = (Style)resources["FocusConnectionButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        WindowsThemeResources.ApplyAliases(ActionButton, "ConnectionButtonResourceAliases");
        AutomationProperties.SetAutomationId(ActionButton, actionId);
        WindowsControlHints.SetDescription(ActionButton, actionDescription);

        FrameworkElement summary;
        if (caption == null)
        {
            Status.VerticalAlignment = VerticalAlignment.Center;
            _verifiedMark = CreateVerificationMark(resources);
            var inline = new Grid { ColumnSpacing = 7 };
            inline.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            inline.ColumnDefinitions.Add(new ColumnDefinition());
            inline.Children.Add(_verifiedMark);
            Grid.SetColumn(Status, 1);
            inline.Children.Add(Status);
            summary = inline;
        }
        else
        {
            Status.Visibility = Visibility.Collapsed;
            var captionText = new TextBlock { Style = (Style)resources["FormWrappingTextStyle"] };
            WindowsSettingsFormRow.SetCaption(captionText, caption);
            var stacked = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            stacked.Children.Add(captionText);
            stacked.Children.Add(Status);
            summary = stacked;
        }

        var row = WindowsSettingsFormRow.Create(summary, ActionButton, compact: true);
        if (caption != null)
        {
            row.BorderThickness = new Thickness(0);
        }
        Content = row;
    }

    /// <summary>Shows the inline success mark after the caller verifies the connection.</summary>
    internal void ShowVerificationMark(bool visible)
    {
        if (_verifiedMark != null)
        {
            _verifiedMark.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>Builds the decorative mark that accompanies the live success text.</summary>
    private static Border CreateVerificationMark(ResourceDictionary resources)
    {
        var mark = new Border
        {
            Style = (Style)resources["ConnectionVerificationBadgeStyle"],
            Child = new FontIcon { Style = (Style)resources["ConnectionVerificationGlyphStyle"] }
        };
        AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
        return mark;
    }
}
