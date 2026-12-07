/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared native preview layout
 * Human guidance: reuse the preview frame while preserving each preview's behavior
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarkVibe.Windows;

/// <summary>Pins a preview header above a body that fills the remaining space.</summary>
public sealed partial class WindowsDocumentPreviewFrame : UserControl
{
    private readonly Grid _layout = new();
    private WindowsPanelHeader? _header;
    private FrameworkElement? _body;

    /// <summary>Creates two layout slots while leaving focus and surface styling to the caller.</summary>
    public WindowsDocumentPreviewFrame()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition());
        Content = _layout;
    }

    /// <summary>Gets or sets the pinned header with caller-owned captions and actions.</summary>
    public WindowsPanelHeader? Header
    {
        get => _header;
        set
        {
            ReplaceSlot(_header, value, row: 0);
            _header = value;
        }
    }

    /// <summary>Gets or sets the viewer or scroller occupying the remaining frame.</summary>
    public FrameworkElement? Body
    {
        get => _body;
        set
        {
            ReplaceSlot(_body, value, row: 1);
            _body = value;
        }
    }

    /// <summary>Places a caller-owned child while preserving heading-first tab order.</summary>
    private void ReplaceSlot(FrameworkElement? previous, FrameworkElement? next, int row)
    {
        if (ReferenceEquals(previous, next))
        {
            return;
        }
        if (previous != null)
        {
            _layout.Children.Remove(previous);
        }
        if (next != null)
        {
            Grid.SetRow(next, row);
            _layout.Children.Insert(row == 0 ? 0 : _layout.Children.Count, next);
        }
    }
}
