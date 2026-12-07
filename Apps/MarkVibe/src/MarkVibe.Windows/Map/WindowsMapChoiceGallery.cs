/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared native map choice gallery and selection state
 * Human guidance: reuse the map customization controls while preserving their behavior
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Shows a single-choice gallery with a native form row and caller-owned selection.</summary>
internal sealed class WindowsMapChoiceGallery
{
    private readonly string _captionKey;
    private readonly TextBlock _caption = Caption(14);
    private readonly TextBlock _selection = Caption(12);
    private readonly Dictionary<string, (string LabelKey, ToggleButton Button)> _choices = new(StringComparer.Ordinal);
    private readonly SolidColorBrush _selectedBorder = new(Color.FromArgb(255, 98, 184, 255));
    private readonly SolidColorBrush _unselectedBorder = new(Color.FromArgb(0, 0, 0, 0));

    /// <summary>Exposes the form row so its parent can align it with the other galleries.</summary>
    internal Border Row { get; }

    /// <summary>Requests a choice while the caller remains responsible for accepting and refreshing it.</summary>
    internal event Action<string>? SelectionRequested;

    /// <summary>Creates keyboard-accessible choices in the supplied order with caller-provided visuals.</summary>
    internal WindowsMapChoiceGallery(string captionKey, IEnumerable<(string Value, string LabelKey)> options,
        Func<string, FrameworkElement> createVisual)
    {
        _captionKey = captionKey;
        var labels = new StackPanel { Spacing = 2 };
        labels.Children.Add(_caption);
        labels.Children.Add(_selection);
        var gallery = new NativeWrapPanel { Spacing = 6 };
        AutomationProperties.SetLabeledBy(gallery, _caption);
        Row = WindowsSettingsFormRow.Create(labels, gallery, compact: true);

        foreach (var (value, labelKey) in options)
        {
            var button = GalleryChoice(labelKey, createVisual(value));
            button.Click += (_, _) => SelectionRequested?.Invoke(value);
            gallery.Children.Add(button);
            _choices.Add(value, (labelKey, button));
        }
    }

    /// <summary>Reflects the accepted value with a localized caption and keeps the current keyboard focus.</summary>
    internal void UpdateSelection(string value)
    {
        WindowsSettingsFormRow.SetCaption(_caption, T(_captionKey));
        _selection.Text = _choices.TryGetValue(value, out var choice) ? T(choice.LabelKey) : "";
        foreach (var (key, option) in _choices)
        {
            var selected = key == value;
            option.Button.IsChecked = selected;
            option.Button.BorderBrush = selected ? _selectedBorder : _unselectedBorder;
            AutomationProperties.SetHelpText(option.Button, selected ? T("Selected") : "");
        }
    }

    /// <summary>Creates a keyboard-accessible gallery choice with a localized name and tooltip.</summary>
    private static ToggleButton GalleryChoice(string labelKey, FrameworkElement glyph)
    {
        var caption = T(labelKey);
        var button = new ToggleButton
        {
            Content = glyph,
            Width = 39,
            Height = 39,
            Padding = new Thickness(5),
            BorderThickness = new Thickness(2)
        };
        AutomationProperties.SetName(button, caption);
        ToolTipService.SetToolTip(button, caption);
        return button;
    }

    /// <summary>Creates a wrapping caption that the form can align in its label column.</summary>
    private static TextBlock Caption(double fontSize) => new()
    {
        FontSize = fontSize,
        FontWeight = FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center
    };
}
