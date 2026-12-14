using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private const double MenuButtonWidth = 34;
    private readonly SolidColorBrush menuAccent = new();
    private readonly SolidColorBrush historyInk = new(), sourcesInk = new();
    private readonly List<(FontIcon Icon, uint Light, uint Dark)> menuIcons = [];
    private readonly Flyout widgetMenu = new() { ShouldConstrainToRootBounds = false };
    private readonly StackPanel commands = new() { Spacing = 2 };
    private readonly Expander dockSection = new() { HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 36, Padding = new(8, 4, 8, 4) };
    private readonly TextBlock dockStatus = Text("", 12);
    private readonly Dictionary<string, RadioButton> dockChoices = [];
    private readonly TextBlock menuWarning = Text("", 12);
    private Button menuButton = null!, undockCommand = null!, autoSizeCommand = null!;
    private Grid pinRow = null!;
    private ToggleSwitch compactMode = null!, alwaysOnTop = null!;
    private bool syncingMenu;

    private void BuildWidgetMenu()
    {
        var dots = new FontIcon { Glyph = "\uE712", FontSize = 24, Foreground = menuAccent, IsHitTestVisible = false };
        menuButton = Button(dots, "Widget menu");
        menuButton.Width = MenuButtonWidth;
        menuButton.Height = 30;
        menuButton.MinWidth = menuButton.MinHeight = 0;
        menuButton.Padding = new(0);
        menuButton.Margin = new(TileSpacing, 0, 0, 0);
        menuButton.VerticalAlignment = VerticalAlignment.Top;
        AutomationProperties.SetAutomationId(menuButton, "WidgetMenu");
        menuButton.Flyout = widgetMenu;
        var scroll = new ScrollViewer
        {
            Content = commands, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        widgetMenu.Content = scroll;

        AddOpenAILinks();
        commands.Children.Add(MenuCommand("Settings", MenuIcon("\uE713", 0x2167A5, 0x8CCCFF), () => _ = ShowSettingsAsync()));
        commands.Children.Add(MenuCommand("Token history", TokenHistoryWindow.CreatePulse(historyInk), ShowTokenHistory));
        commands.Children.Add(MenuCommand("Token sources", SourcesIcon(), ShowCounterDetails));
        commands.Children.Add(MenuCommand(ModelCostsTitle, MenuIcon("\uE9D9", 0x9A5104, 0xFFBB67), ShowModelCosts));
        menuWarning.Foreground = WarningText;
        menuWarning.Margin = new(38, 0, 8, 4);
        menuWarning.MaxLines = 3;
        menuWarning.TextTrimming = TextTrimming.CharacterEllipsis;
        menuWarning.Visibility = Visibility.Collapsed;
        commands.Children.Add(menuWarning);
        commands.Children.Add(MenuSeparator());

        commands.Children.Add(MenuSwitch("Compact mode", "CompactModeSwitch", MenuIcon("\uE8A9", 0x5C41A3, 0xC7AAFF),
            SetCompactMode, out compactMode));
        pinRow = MenuSwitch("Always on top", "AlwaysOnTopSwitch", MenuIcon("\uE718", 0x9A5104, 0xFFBB67),
            enabled => UpdateSettings(next => next.AlwaysOnTop = enabled), out alwaysOnTop);
        commands.Children.Add(pinRow);
        autoSizeCommand = MenuCommand("Auto size", MenuIcon("\uE740", 0x2167A5, 0x8CCCFF), AutoSizeWidget);
        commands.Children.Add(autoSizeCommand);
        BuildDockSection();
        commands.Children.Add(dockSection);
        commands.Children.Add(MenuSeparator());

        commands.Children.Add(MenuCommand("About OpenAI Usage", MenuIcon("\uE946", 0x496F21, 0xAFDC78), () => _ = ShowAboutAsync()));
        commands.Children.Add(MenuCommand("VibeWare manifesto", MenuIcon("\uE8A1", 0x984479, 0xF3A6D8), () => OpenLink(ManifestoUrl)));
        commands.Children.Add(MenuSeparator());
        commands.Children.Add(MenuCommand("Exit", MenuIcon("\uE8BB", 0xA9313B, 0xFF8F98), ExitApplication));

        widgetMenu.Opening += (_, _) =>
        {
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id,
                Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).WorkArea;
            double scale = root.XamlRoot?.RasterizationScale ?? 1;
            scroll.Width = Math.Min(326, area.Width / scale * .9);
            scroll.MaxHeight = area.Height / scale * .86;
            if (scroll.IsLoaded) scroll.ChangeView(null, 0, null, true);
            RefreshMenuState();
            UpdateMenuStatus(opening: true);
        };
        widgetMenu.Closed += (_, _) => dockSection.IsExpanded = false;
        ApplyMenuTheme(root.RequestedTheme == ElementTheme.Dark);
    }

    private void BuildDockSection()
    {
        dockStatus.Foreground = SecondaryText;
        dockStatus.VerticalAlignment = VerticalAlignment.Center;
        dockSection.Header = MenuRow(MenuIcon("\uE8A7", 0x08726A, 0x68DBC4), Text("Dock", 14), dockStatus);
        AutomationProperties.SetAutomationId(dockSection, "DockSection");
        var grid = new Grid { ColumnSpacing = 4 };
        for (int i = 0; i < 2; i++) grid.ColumnDefinitions.Add(new());
        for (int i = 0; i < 3; i++) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        AddEdge("top", "Top", 0, 0);
        AddEdge("bottom", "Bottom", 0, 1);
        AddEdge("left", "Left", 1, 0);
        AddEdge("right", "Right", 1, 1);
        undockCommand = MenuCommand("Undock", MenuIcon("\uE77A", 0x984479, 0xF3A6D8), UndockWidget);
        Grid.SetRow(undockCommand, 2);
        Grid.SetColumnSpan(undockCommand, 2);
        grid.Children.Add(undockCommand);
        dockSection.Content = grid;

        void AddEdge(string edge, string label, int row, int column)
        {
            var choice = new RadioButton { Content = label, GroupName = "DockEdge", MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetAutomationId(choice, "Dock" + label);
            choice.Checked += (_, _) =>
            {
                if (syncingMenu || dockedEdge == edge) return;
                widgetMenu.Hide();
                DockWidget(edge);
                RefreshMenuState();
            };
            Grid.SetRow(choice, row);
            Grid.SetColumn(choice, column);
            grid.Children.Add(choice);
            dockChoices.Add(edge, choice);
        }
    }

    private static Border MenuSeparator() => new() { Height = 1, Margin = new(8, 5, 8, 5), Background = SecondaryText, Opacity = .25 };

    private FontIcon MenuIcon(string glyph, uint light, uint dark)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
        menuIcons.Add((icon, light, dark));
        return icon;
    }

    private void ApplyMenuTheme(bool dark)
    {
        menuAccent.Color = systemSettings.GetColorValue(global::Windows.UI.ViewManagement.UIColorType.Accent);
        historyInk.Color = Rgb(dark ? 0x4ACFCDu : 0x006D78u);
        sourcesInk.Color = Rgb(dark ? 0x7CE897u : 0x176937u);
        foreach (var (icon, light, darkColor) in menuIcons)
            icon.Foreground = new SolidColorBrush(Rgb(dark ? darkColor : light));
    }

    private Border SourcesIcon() => new()
    {
        Width = 17, Height = 15, CornerRadius = new(2), BorderThickness = new(1.3), BorderBrush = sourcesInk,
        Child = new Grid
        {
            Children =
            {
                new Border { BorderBrush = sourcesInk, BorderThickness = new(0, 1, 0, 1), Height = 5, VerticalAlignment = VerticalAlignment.Center },
                new Border { Background = sourcesInk, Width = 1, Margin = new(5, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left }
            }
        }
    };

    private Grid MenuSwitch(string label, string id, FontIcon icon, Action<bool> change, out ToggleSwitch toggle)
    {
        var control = new ToggleSwitch
        {
            OnContent = null, OffContent = null, MinWidth = 0, Width = 42,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(control, label);
        AutomationProperties.SetAutomationId(control, id);
        control.Toggled += (_, _) =>
        {
            if (!syncingMenu) change(control.IsOn);
        };
        var row = MenuRow(icon, Text(label, 14), control);
        row.Padding = new(8, 0, 8, 0);
        row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var child in row.Children)
            if (child != control) child.IsHitTestVisible = false;
        row.Tapped += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, row)) control.IsOn = !control.IsOn;
        };
        toggle = control;
        return row;
    }

    private Button MenuCommand(string label, UIElement icon, Action action) =>
        MenuAction(label, MenuRow(icon, Text(label, 14), null), action);

    private Button MenuAction(string label, Grid content, Action action)
    {
        var button = Button(content, label);
        ToolTipService.SetToolTip(button, null);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new(8, 0, 8, 0);
        button.Click += (_, _) =>
        {
            widgetMenu.Hide();
            action();
        };
        return button;
    }

    private static Grid MenuRow(UIElement icon, FrameworkElement label, FrameworkElement? trailing)
    {
        var row = new Grid { ColumnSpacing = 10, MinHeight = 36 };
        row.ColumnDefinitions.Add(new() { Width = new(20) });
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(icon);
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        if (trailing is not null)
        {
            Grid.SetColumn(trailing, 2);
            row.Children.Add(trailing);
        }
        return row;
    }

    private void RefreshMenuState()
    {
        if (compactMode is null) return;
        syncingMenu = true;
        compactMode.IsOn = IsCompact;
        alwaysOnTop.IsOn = settings.AlwaysOnTop;
        foreach (var (edge, choice) in dockChoices)
            choice.IsChecked = edge == dockedEdge;
        syncingMenu = false;
        pinRow.Visibility = IsDocked ? Visibility.Collapsed : Visibility.Visible;
        undockCommand.Visibility = IsDocked ? Visibility.Visible : Visibility.Collapsed;
        dockStatus.Text = dockedEdge is null ? "Floating" : (string)dockChoices[dockedEdge].Content;
        AutomationProperties.SetName(dockSection, $"Dock, {dockStatus.Text}");
        autoSizeCommand.Visibility = IsDocked ? Visibility.Collapsed : Visibility.Visible;
        widgetMenu.Placement = dockedEdge switch
        {
            "bottom" => FlyoutPlacementMode.TopEdgeAlignedRight,
            "left" => FlyoutPlacementMode.RightEdgeAlignedTop,
            "right" => FlyoutPlacementMode.LeftEdgeAlignedTop,
            _ => FlyoutPlacementMode.BottomEdgeAlignedRight
        };
    }

    private void UpdateMenuStatus(bool opening = false)
    {
        if (opening || widgetMenu.IsOpen) UpdateCodexStatus();
        string? warning = dockError ?? settingsError ?? (!state.Connected ? state.Status : null);
        if (string.IsNullOrWhiteSpace(warning) && !state.Connected) warning = "Check the Codex connection in Settings.";
        warning ??= "";
        if (menuWarning.Text == warning) return;
        menuWarning.Text = warning;
        ToolTipService.SetToolTip(menuWarning, warning);
        menuWarning.Visibility = warning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(menuButton, warning.Length == 0 ? "Widget menu" : warning);
        AutomationProperties.SetHelpText(menuButton, warning);
    }
}
