/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; reusable panel heading, actions and dismissal layout
 * Human guidance: reuse the Focus controls while preserving each panel's behavior
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarkVibe.Windows;

/// <summary>Arranges a panel heading with optional actions and a native dismiss button.</summary>
public sealed partial class WindowsPanelHeader : UserControl
{
    private readonly Grid _layout = new();
    private readonly ColumnDefinition _actionColumn = new() { Width = GridLength.Auto };
    private FrameworkElement? _heading;
    private FrameworkElement? _actions;
    private Button? _dismissButton;
    private double _stackActionsBelowWidth;

    /// <summary>Creates a header that leaves focus, actions and dismissal to its owner.</summary>
    public WindowsPanelHeader()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        _layout.ColumnDefinitions.Add(new ColumnDefinition());
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        SizeChanged += (_, args) => PositionActions(args.NewSize.Width);
        Content = _layout;
    }

    /// <summary>Gets or sets the heading, including any subtitle supplied by the caller.</summary>
    public FrameworkElement? Heading
    {
        get => _heading;
        set
        {
            ReplaceChild(_heading, value);
            _heading = value;
        }
    }

    /// <summary>Gets or sets the group of actions other than dismissal.</summary>
    public FrameworkElement? Actions
    {
        get => _actions;
        set
        {
            ReplaceChild(_actions, value);
            _actions = value;
            PositionActions(ActualWidth);
        }
    }

    /// <summary>Gets or sets the dismiss button so the caller can retain its focus and command handling.</summary>
    public Button? DismissButton
    {
        get => _dismissButton;
        set
        {
            ReplaceChild(_dismissButton, value);
            _dismissButton = value;
            PositionActions(ActualWidth);
        }
    }

    /// <summary>Gets or sets the spacing between the heading and action columns.</summary>
    public double ColumnGap
    {
        get => _layout.ColumnSpacing;
        set => _layout.ColumnSpacing = value;
    }

    /// <summary>Gets or sets the spacing before the compact action row.</summary>
    public double RowGap
    {
        get => _layout.RowSpacing;
        set => _layout.RowSpacing = value;
    }

    /// <summary>Gets or sets the padding around the header content.</summary>
    public Thickness HeaderPadding
    {
        get => _layout.Padding;
        set => _layout.Padding = value;
    }

    /// <summary>Gets or sets the width below which actions flow under the heading. Zero keeps them inline.</summary>
    public double StackActionsBelowWidth
    {
        get => _stackActionsBelowWidth;
        set
        {
            _stackActionsBelowWidth = value;
            PositionActions(ActualWidth);
        }
    }

    /// <summary>Places the dismiss button at the end and moves the other actions as a group.</summary>
    private void PositionActions(double width)
    {
        var needsActionColumn = _actions is not null && _dismissButton is not null;
        if (needsActionColumn && _layout.ColumnDefinitions.Count == 2)
        {
            _layout.ColumnDefinitions.Insert(1, _actionColumn);
        }
        else if (!needsActionColumn && _layout.ColumnDefinitions.Count == 3)
        {
            _layout.ColumnDefinitions.RemoveAt(1);
        }

        if (_dismissButton is { } dismiss)
        {
            Grid.SetColumn(dismiss, _layout.ColumnDefinitions.Count - 1);
        }
        if (_actions is { } actions)
        {
            var stacked = width < _stackActionsBelowWidth;
            Grid.SetRow(actions, stacked ? 1 : 0);
            Grid.SetColumn(actions, stacked ? 0 : 1);
            Grid.SetColumnSpan(actions, stacked ? _layout.ColumnDefinitions.Count : 1);
        }
    }

    /// <summary>Replaces a header slot while keeping the caller's native element and events.</summary>
    private void ReplaceChild(FrameworkElement? previous, FrameworkElement? next)
    {
        if (previous == next)
        {
            return;
        }
        if (previous is not null)
        {
            _layout.Children.Remove(previous);
        }
        if (next is not null)
        {
            _layout.Children.Add(next);
        }
    }
}
