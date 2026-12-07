/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared search field and decorative lens
 * Human guidance: reuse the Focus controls across document and folder search
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace MarkVibe.Windows;

/// <summary>Decorates a native text box with a search lens and optional watermark behavior.</summary>
public sealed partial class WindowsSearchField : UserControl
{
    private readonly Grid _layout = new();
    private readonly FontIcon _lens;
    private TextBox? _editor;
    private bool _showLensOnlyWhenIdle;

    /// <summary>Creates the decorative lens without adding a tab stop or intercepting input.</summary>
    public WindowsSearchField()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _lens = new FontIcon
        {
            Glyph = "\uE721",
            Style = (Style)Application.Current.Resources["SearchFieldLensStyle"],
            FontSize = WindowsThemeResources.Size("UiIconSize15"),
            Margin = new Thickness(9, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(_lens, AccessibilityView.Raw);
        _layout.Children.Add(_lens);
        Content = _layout;
    }

    /// <summary>Gets or sets the native editor, whose input events and search behavior belong to the caller.</summary>
    public TextBox? Editor
    {
        get => _editor;
        set
        {
            if (_editor == value)
            {
                return;
            }

            if (_editor is { } previous)
            {
                previous.TextChanged -= OnEditorChanged;
                previous.GotFocus -= OnEditorFocusChanged;
                previous.LostFocus -= OnEditorFocusChanged;
                _layout.Children.Remove(previous);
            }

            _editor = value;
            if (value is not null)
            {
                _layout.Children.Insert(0, value);
                value.TextChanged += OnEditorChanged;
                value.GotFocus += OnEditorFocusChanged;
                value.LostFocus += OnEditorFocusChanged;
            }
            UpdateLens();
        }
    }

    /// <summary>Gets or sets the horizontal inset of the lens within the native field.</summary>
    public double LensInset
    {
        get => _lens.Margin.Left;
        set => _lens.Margin = new Thickness(value, 0, 0, 0);
    }

    /// <summary>Gets or sets the size of the lens glyph.</summary>
    public double LensSize
    {
        get => _lens.FontSize;
        set => _lens.FontSize = value;
    }

    /// <summary>Gets or sets whether the lens is visible only in an empty, unfocused field.</summary>
    public bool ShowLensOnlyWhenIdle
    {
        get => _showLensOnlyWhenIdle;
        set
        {
            _showLensOnlyWhenIdle = value;
            UpdateLens();
        }
    }

    /// <summary>Updates the watermark when text is typed or assigned programmatically.</summary>
    private void OnEditorChanged(object sender, TextChangedEventArgs args) => UpdateLens();

    /// <summary>Updates the watermark as the editor gains or loses keyboard focus.</summary>
    private void OnEditorFocusChanged(object sender, RoutedEventArgs args) => UpdateLens();

    /// <summary>Hides an idle lens while content or a caret occupies its space.</summary>
    private void UpdateLens()
    {
        var visible = !_showLensOnlyWhenIdle || _editor is { Text.Length: 0, FocusState: FocusState.Unfocused };
        _lens.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }
}
