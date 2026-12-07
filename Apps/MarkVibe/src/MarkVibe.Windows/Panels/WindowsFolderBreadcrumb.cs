/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; accessible one-row Windows folder breadcrumb
 * Human guidance: use clickable path segments and native folder commands in the status bar
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Presents the owning workspace's folder path as a compact row of native commands.</summary>
internal sealed class WindowsFolderBreadcrumb : UserControl
{
    private readonly StackPanel _segments = new()
    {
        Orientation = Orientation.Horizontal,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly ScrollViewer _scroll;
    private IReadOnlyList<DesktopFolderBreadcrumbItem> _folders = [];
    private Button? _current;
    private bool _positionQueued;

    /// <summary>Requests that the captured breadcrumb folder become the workspace.</summary>
    internal event Action<DesktopFolderBreadcrumbItem>? NavigateRequested;

    /// <summary>Requests that the captured breadcrumb folder be opened in Windows File Explorer.</summary>
    internal event Action<DesktopFolderBreadcrumbItem>? ExploreRequested;

    /// <summary>Creates a single-row path which can scroll horizontally at narrow widths.</summary>
    internal WindowsFolderBreadcrumb()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Center;
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(this, "FolderBreadcrumb");

        _scroll = new ScrollViewer
        {
            Content = _segments,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            ZoomMode = ZoomMode.Disabled,
            IsTabStop = false
        };
        var folderIcon = new FontIcon
        {
            Glyph = "\uE8B7",
            FontSize = WindowsThemeResources.Size("UiIconSize14"),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(folderIcon, AccessibilityView.Raw);
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_scroll, 1);
        row.Children.Add(folderIcon);
        row.Children.Add(_scroll);
        Content = row;
        SizeChanged += (_, _) => ShowCurrent(restoreFocus: false);

        Loaded += (_, _) =>
        {
            UiStrings.Changed += Rebuild;
            Rebuild();
        };
        Unloaded += (_, _) => UiStrings.Changed -= Rebuild;
    }

    /// <summary>Shows an ordered drive-to-folder path and leaves an unchanged row mounted.</summary>
    internal void SetFolders(IReadOnlyList<DesktopFolderBreadcrumbItem> folders)
    {
        if (_folders.SequenceEqual(folders))
        {
            return;
        }

        _folders = folders.ToArray();
        Rebuild();
    }

    /// <summary>Projects the path and current language without losing keyboard access after navigation.</summary>
    private void Rebuild()
    {
        var restoreFocus = _segments.Children.OfType<Button>().Any(button => button.FocusState == FocusState.Keyboard);
        _segments.Children.Clear();
        _current = null;
        for (var index = 0; index < _folders.Count; index++)
        {
            if (index > 0)
            {
                _segments.Children.Add(Separator());
            }

            var isCurrent = index == _folders.Count - 1;
            var button = Segment(_folders[index], index, isCurrent);
            _segments.Children.Add(button);
            if (isCurrent)
            {
                _current = button;
            }
        }

        Visibility = _current == null ? Visibility.Collapsed : Visibility.Visible;
        if (_current != null)
        {
            ShowCurrent(restoreFocus);
        }
    }

    /// <summary>Creates one labeled navigation command with its own keyboard and pointer context menu.</summary>
    private Button Segment(DesktopFolderBreadcrumbItem item, int index, bool isCurrent)
    {
        var resources = Application.Current.Resources;
        var label = new TextBlock
        {
            Text = item.Label,
            FontSize = WindowsThemeResources.Size("UiTextSize12"),
            FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 200
        };
        if (!isCurrent)
        {
            label.Style = (Style)resources["SettingsDescriptionStyle"];
        }

        var button = new Button
        {
            Content = label,
            Style = (Style)resources[isCurrent ? "FolderBreadcrumbCurrentButtonStyle" : "SubtleButtonStyle"],
            MinWidth = 0,
            MinHeight = 24,
            Padding = new Thickness(5, 1, 5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            ContextFlyout = FolderCommands(item)
        };
        AutomationProperties.SetAutomationId(button, $"FolderBreadcrumbSegment{index}");
        AutomationProperties.SetName(button, item.Label);
        AutomationProperties.SetHelpText(button, item.FullPath);
        ToolTipService.SetToolTip(button, item.FullPath);
        button.Click += (_, _) => NavigateRequested?.Invoke(item);
        WindowsUiFont.ApplyTo(label);
        WindowsUiFont.ApplyTo(button);
        return button;
    }

    /// <summary>Uses the platform's context gesture, context key and Escape handling for folder actions.</summary>
    private MenuFlyout FolderCommands(DesktopFolderBreadcrumbItem item)
    {
        var navigate = new MenuFlyoutItem { Text = T("Go to this folder"), Icon = new FontIcon { Glyph = "\uE72A" } };
        var reveal = new MenuFlyoutItem { Text = T("Open in File Explorer"), Icon = new FontIcon { Glyph = "\uE8B7" } };
        navigate.Click += (_, _) => NavigateRequested?.Invoke(item);
        reveal.Click += (_, _) => ExploreRequested?.Invoke(item);
        var menu = new MenuFlyout();
        menu.Items.Add(reveal);
        menu.Items.Add(navigate);
        WindowsPaperSurface.AttachFlyout(menu);
        WindowsUiFont.ApplyTo(menu);
        return menu;
    }

    /// <summary>Separates consecutive components visually without adding another tab stop.</summary>
    private static TextBlock Separator()
    {
        var separator = new TextBlock
        {
            Text = "›",
            FontSize = WindowsThemeResources.Size("UiTextSize12"),
            Style = (Style)Application.Current.Resources["SettingsDescriptionStyle"],
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(separator, AccessibilityView.Raw);
        WindowsUiFont.ApplyTo(separator);
        return separator;
    }

    /// <summary>Reveals the current folder after layout measures the updated path.</summary>
    private void ShowCurrent(bool restoreFocus)
    {
        if (_positionQueued)
        {
            return;
        }

        _positionQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _positionQueued = false;
            if (!IsLoaded || _current == null)
            {
                return;
            }

            _scroll.ChangeView(_scroll.ScrollableWidth, null, null, disableAnimation: true);
            if (restoreFocus)
            {
                _current.Focus(FocusState.Keyboard);
            }
        });
    }
}
