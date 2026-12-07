/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native paper sample presentation
 * Human guidance: keep the native gallery selection and preserve paper previews in each theme
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace MarkVibe.Windows;

/// <summary>Presents one paper sample and mirrors the surrounding item's selection.</summary>
internal sealed class WindowsPaperSwatchTile : UserControl
{
    private readonly string _id;
    private readonly Border _sample;
    private readonly Border _selectionMark;
    private readonly FontIcon _selectionGlyph;

    /// <summary>Builds the sample and its caption without adding a keyboard target inside the gallery item.</summary>
    internal WindowsPaperSwatchTile(string id, string label)
    {
        _id = id;
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Top;
        _selectionGlyph = new FontIcon { Glyph = "\uE73E", FontSize = WindowsThemeResources.Size("UiIconSize12") };
        _selectionMark = new Border
        {
            Child = _selectionGlyph,
            Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Margin = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed, IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(_selectionMark, AccessibilityView.Raw);
        _sample = new Border { Height = 68, CornerRadius = new CornerRadius(8), Child = _selectionMark };

        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(_sample);
        content.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        Content = content;
    }

    /// <summary>Applies the current material and selection colors supplied by the owning gallery.</summary>
    internal void ApplyAppearance(bool contrast, bool dark, Color systemBackground, Brush markBackground, Brush markForeground)
    {
        _selectionMark.Background = markBackground;
        _selectionGlyph.Foreground = markForeground;
        if (contrast || _id == ReaderPaper.ThemeBackground)
        {
            _sample.Background = contrast
                ? new SolidColorBrush(systemBackground)
                : (Brush)WindowsThemeResources.Palette(dark)["SharedPaperBrush"];
            return;
        }

        var mode = dark ? "dark" : "light";
        var tile = new Uri($"ms-appx:///app/images/paper-{_id}-{mode}.png");
        _sample.Background = new ImageBrush { Stretch = Stretch.None, ImageSource = new BitmapImage(tile) };
    }

    /// <summary>Reflects native selection through a check mark and sample outline.</summary>
    internal void SetSelected(bool selected)
    {
        _selectionMark.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        _sample.BorderThickness = new Thickness(selected ? 1 : 0);
        _sample.BorderBrush = selected ? _selectionMark.Background : null;
    }
}
