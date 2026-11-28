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
    private readonly List<(FontIcon Icon, uint Light, uint Dark)> menuIcons = [];
    private readonly Flyout widgetMenu = new() { ShouldConstrainToRootBounds = false };
    private readonly StackPanel commands = new() { Spacing = 2, Width = 218 };
    private readonly Expander dockSection = new() { HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 36, Padding = new(8, 4, 8, 4) };
    private readonly TextBlock dockStatus = Text("", 12);
    private readonly Dictionary<string, RadioButton> dockChoices = [];
    private readonly TextBlock menuWarning = Text("", 12);
    private Button menuButton = null!, pinCommand = null!, undockCommand = null!, autoSizeCommand = null!;
    private ToggleSwitch compactMode = null!;
    private TextBlock pinCaption = null!;
    private FontIcon pinIcon = null!;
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
        widgetMenu.Content = commands;

        pinIcon = MenuIcon("\uE718", 0x9A5104, 0xFFBB67);
        pinCaption = Text("Pin on top", 14);
        pinCommand = MenuCommand("Pin on top", pinIcon, () =>
            UpdateSettings(next => next.AlwaysOnTop = !next.AlwaysOnTop), pinCaption);
        commands.Children.Add(pinCommand);

        compactMode = new ToggleSwitch
        {
            OnContent = null, OffContent = null, MinWidth = 0, Width = 42,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(compactMode, "Compact mode");
        AutomationProperties.SetAutomationId(compactMode, "CompactModeSwitch");
        compactMode.Toggled += (_, _) =>
        {
            if (!syncingMenu) SetDetailsOpen(!compactMode.IsOn);
        };
        var compactRow = MenuRow(MenuIcon("\uE8A9", 0x5C41A3, 0xC7AAFF), Text("Compact mode", 14), compactMode);
        compactRow.Padding = new(8, 0, 8, 0);
        compactRow.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var child in compactRow.Children)
            if (child != compactMode) child.IsHitTestVisible = false;
        compactRow.Tapped += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, compactRow)) compactMode.IsOn = !compactMode.IsOn;
        };
        commands.Children.Add(compactRow);

        BuildDockSection();
        commands.Children.Add(dockSection);
        autoSizeCommand = MenuCommand("Auto size", MenuIcon("\uE740", 0x2167A5, 0x8CCCFF), AutoSizeWidget);
        commands.Children.Add(autoSizeCommand);
        commands.Children.Add(MenuCommand("Settings", MenuIcon("\uE713", 0x2167A5, 0x8CCCFF), () => _ = ShowSettingsAsync()));
        commands.Children.Add(MenuSeparator());
        commands.Children.Add(MenuCommand("About", MenuIcon("\uE946", 0x496F21, 0xAFDC78), () => _ = ShowAboutAsync()));
        commands.Children.Add(MenuCommand("VibeWare", MenuIcon("\uE8A1", 0x984479, 0xF3A6D8), () => OpenLink(ManifestoUrl)));
        commands.Children.Add(MenuSeparator());
        commands.Children.Add(MenuCommand("Exit", MenuIcon("\uE8BB", 0xA9313B, 0xFF8F98), ExitApplication));

        menuWarning.Foreground = WarningText;
        menuWarning.Margin = new(8, 4, 8, 0);
        menuWarning.Visibility = Visibility.Collapsed;
        commands.Children.Add(menuWarning);
        widgetMenu.Opening += (_, _) =>
        {
            RefreshMenuState();
            UpdateMenuStatus();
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
        foreach (var (icon, light, darkColor) in menuIcons)
            icon.Foreground = new SolidColorBrush(Rgb(dark ? darkColor : light));
    }

    private Button MenuCommand(string label, FontIcon icon, Action action, TextBlock? caption = null)
    {
        var button = Button(MenuRow(icon, caption ?? Text(label, 14), null), label);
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

    private static Grid MenuRow(FontIcon icon, TextBlock label, FrameworkElement? trailing)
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
        foreach (var (edge, choice) in dockChoices)
            choice.IsChecked = edge == dockedEdge;
        syncingMenu = false;
        pinCaption.Text = settings.AlwaysOnTop ? "Unpin" : "Pin on top";
        pinIcon.Glyph = settings.AlwaysOnTop ? "\uE77A" : "\uE718";
        AutomationProperties.SetName(pinCommand, pinCaption.Text);
        pinCommand.Visibility = IsDocked ? Visibility.Collapsed : Visibility.Visible;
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

    private void UpdateMenuStatus()
    {
        string? warning = dockError ?? settingsError ?? (!state.Connected ? state.Status : null);
        if (string.IsNullOrWhiteSpace(warning) && !state.Connected) warning = "Check the Codex connection in Settings.";
        warning ??= "";
        if (menuWarning.Text == warning) return;
        menuWarning.Text = warning;
        menuWarning.Visibility = warning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(menuButton, warning.Length == 0 ? "Widget menu" : warning);
        AutomationProperties.SetHelpText(menuButton, warning);
    }
}
