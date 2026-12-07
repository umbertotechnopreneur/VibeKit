/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native assistant welcome layout and prompt shortcuts
 * Human guidance: use one speech bubble and four flat document action rows
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Presents suggestions for the first prompt about the active document.</summary>
internal sealed class WindowsAiWelcome : UserControl
{
    /// <summary>Associates each native row's accessibility identity and localized label with its editable prompt.</summary>
    private sealed record Suggestion(string AutomationId, string Glyph, string Label, string Prompt);

    private static readonly Suggestion[] Suggestions =
    [
        new("AssistantWelcomeSummarize", "\uE8A5", "Summarize the document",
            "Summarize this document in a few key points."),
        new("AssistantWelcomeShorten", "\uE70F", "Shorten the introduction",
            "Shorten this document’s introduction while preserving its main points."),
        new("AssistantWelcomeFixTypos", "\uE73E", "Fix typos",
            "Fix typos in this document without changing its meaning or tone."),
        new("AssistantWelcomeChecklist", "\uE8FD", "Create a checklist",
            "Create a Markdown checklist from the actionable items in this document.")
    ];

    private readonly TextBlock _greeting = new()
    {
        Style = StyleFor("AssistantUserTextStyle"),
        FontSize = WindowsThemeResources.Size("UiTextSize16"),
        FontWeight = FontWeights.SemiBold,
        TextAlignment = TextAlignment.Center
    };
    private readonly List<(Suggestion Suggestion, Button Button, TextBlock Label)> _rows = [];

    /// <summary>Requests that the owner place a localized suggestion in the editable composer.</summary>
    internal event Action<string>? PromptRequested;

    /// <summary>Creates the initial assistant view with four keyboard-accessible suggestions.</summary>
    internal WindowsAiWelcome()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetAutomationId(this, "AssistantWelcome");
        AutomationProperties.SetHeadingLevel(_greeting, AutomationHeadingLevel.Level3);

        var body = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxWidth = 340,
            Spacing = 10,
            Margin = new Thickness(8, 12, 8, 8)
        };
        body.Children.Add(Heading());

        var rows = new StackPanel();
        for (var index = 0; index < Suggestions.Length; index++)
        {
            var button = ActionRow(Suggestions[index]);
            if (index == Suggestions.Length - 1)
            {
                rows.Children.Add(button);
                continue;
            }

            rows.Children.Add(new Border
            {
                Style = StyleFor("AssistantSheetRowStyle"),
                Padding = new Thickness(0),
                Child = button
            });
        }

        body.Children.Add(rows);
        Content = body;
        UpdateLabels();
    }

    /// <summary>Refreshes the greeting and accessible action names for the current app language.</summary>
    internal void UpdateLabels()
    {
        _greeting.Text = T("What would you like to do with the document?");
        foreach (var (suggestion, button, label) in _rows)
        {
            label.Text = T(suggestion.Label);
            AutomationProperties.SetName(button, label.Text);
        }
    }

    /// <summary>Builds the decorative Markdown mark and one speech bubble with a centered tail.</summary>
    private StackPanel Heading()
    {
        var heading = new StackPanel { Spacing = 5 };
        var badge = new Border
        {
            Style = StyleFor("AssistantWelcomeIconFrameStyle"),
            Child = MarkdownMark(),
            IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(badge, AccessibilityView.Raw);
        heading.Children.Add(badge);
        heading.Children.Add(new ContentControl
        {
            Style = StyleFor("SpeechBubbleStyle"),
            Content = _greeting
        });
        return heading;
    }

    /// <summary>Builds a small themed Markdown page and sparkle from native outlined shapes.</summary>
    private static Canvas MarkdownMark()
    {
        var mark = new Canvas
        {
            Width = 54,
            Height = 47,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
        AddStroke(mark, new(6, 5), new(32, 5), new(42, 15), new(42, 45), new(6, 45), new(6, 5));
        AddStroke(mark, new(32, 5), new(32, 15), new(42, 15));
        AddStroke(mark, new(12, 35), new(12, 24), new(17, 29), new(22, 24), new(22, 35));
        AddStroke(mark, new(31, 24), new(31, 35));
        AddStroke(mark, new(27, 31), new(31, 35), new(35, 31));
        AddStroke(mark, new(46, 0.75), new(48, 5), new(52.25, 7), new(48, 9), new(46, 13.25),
            new(44, 9), new(39.75, 7), new(44, 5), new(46, 0.75));
        return mark;
    }

    /// <summary>Draws one decorative stroke in the mark with the shared theme style.</summary>
    private static void AddStroke(Canvas mark, params Point[] vertices)
    {
        var points = new PointCollection();
        foreach (var vertex in vertices)
        {
            points.Add(vertex);
        }

        var stroke = new Polyline
        {
            Style = StyleFor("AssistantWelcomeMarkStyle"),
            Points = points
        };
        AutomationProperties.SetAccessibilityView(stroke, AccessibilityView.Raw);
        mark.Children.Add(stroke);
    }

    /// <summary>Creates a native button with a wrapping action label and a decorative icon.</summary>
    private Button ActionRow(Suggestion suggestion)
    {
        var icon = new FontIcon
        {
            Style = StyleFor("CommandMenuIconStyle"),
            Glyph = suggestion.Glyph,
            FontSize = WindowsThemeResources.Size("UiIconSize16"),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);

        var label = new TextBlock
        {
            Style = StyleFor("AssistantBodyStyle"),
            VerticalAlignment = VerticalAlignment.Center
        };
        var row = new Grid { ColumnSpacing = 9 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(label, 1);
        row.Children.Add(icon);
        row.Children.Add(label);

        var button = new Button
        {
            Style = StyleFor("AssistantWelcomeActionStyle"),
            Content = row
        };
        AutomationProperties.SetAutomationId(button, suggestion.AutomationId);
        button.Click += (_, _) => PromptRequested?.Invoke(T(suggestion.Prompt));
        _rows.Add((suggestion, button, label));
        return button;
    }

    /// <summary>Resolves a named style from the application-wide resource dictionaries.</summary>
    private static Style StyleFor(string key) => (Style)Application.Current.Resources[key];
}
