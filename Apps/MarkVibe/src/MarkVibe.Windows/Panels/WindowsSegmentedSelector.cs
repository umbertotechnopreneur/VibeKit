/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; reusable native segmented selector
 * Human guidance: keep tab geometry stable and the selected segment aligned with the frame
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MarkVibe.Windows;

/// <summary>Frames a native selector and lays out either intrinsic tabs or equal segments across the viewport.</summary>
public sealed partial class WindowsSegmentedSelector : ContentControl
{
    private readonly ScrollViewer _viewport;
    private readonly Style _itemStyle;
    private bool _equalSegments;

    /// <summary>Sets up the shared frame and a scrollable viewport for localized labels in compact windows.</summary>
    public WindowsSegmentedSelector()
    {
        InitializeMaterial();
        Padding = new Thickness(2);
        _itemStyle = (Style)Application.Current.Resources["FocusSegmentItemStyle"];
        _viewport = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false
        };
        Content = _viewport;
    }

    /// <summary>Gets or sets the native selector that owns the items, keyboard navigation and selection events.</summary>
    public SelectorBar? Selector
    {
        get => _viewport.Content as SelectorBar;
        set
        {
            if (value != null)
            {
                value.Padding = new Thickness(0);
                value.HorizontalAlignment = HorizontalAlignment.Left;
            }
            _viewport.Content = value;
        }
    }

    /// <summary>Uses equal shares of the available width for selectors that span a panel or dialog.</summary>
    public bool EqualSegments
    {
        get => _equalSegments;
        set
        {
            if (_equalSegments != value)
            {
                _equalSegments = value;
                InvalidateMeasure();
            }
        }
    }

    /// <summary>Divides the inner span at physical pixel boundaries; intrinsic tabs use both label weights in their template.</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Selector is { Items.Count: > 0 } bar)
        {
            var scale = XamlRoot?.RasterizationScale ?? 1;
            var innerWidth = Math.Max(0, availableSize.Width - Padding.Left - Padding.Right -
                BorderThickness.Left - BorderThickness.Right);
            var equal = EqualSegments && double.IsFinite(innerWidth);
            var pixels = equal ? Math.Round(innerWidth * scale) : 0;
            var count = bar.Items.Count;
            for (var index = 0; index < count; index++)
            {
                var item = bar.Items[index];
                if (item.Style != _itemStyle)
                {
                    item.Style = _itemStyle;
                }
                var width = equal ? (Math.Round(pixels * (index + 1) / count) -
                    Math.Round(pixels * index / count)) / scale : double.NaN;
                if (!item.Width.Equals(width))
                {
                    item.Width = width;
                }
            }
        }
        return base.MeasureOverride(availableSize);
    }
}
