using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media.Animation;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Windows.ApplicationModel;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private Window? settingsWindow;
    private TextBlock? settingsStatus;
    private Action? refreshFieldList;
    private TextBlock? voucherDetails;

    private void CloseSettings() => settingsWindow?.Close();

    private void SetOwnerFor(Window window)
    {
        const int windowOwnerIndex = -8; // GWLP_HWNDPARENT
        nint handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        nint owner = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (SetWindowLongPtr(handle, windowOwnerIndex, owner) == 0 &&
            Marshal.GetLastPInvokeError() is not 0 and var error)
            Diagnostics.Record("window.owner.failed", $"{window.Title} ({error})");
    }

    private void SyncOwnedWindowZOrder(Window? window)
    {
        if (window?.AppWindow.Presenter is not OverlappedPresenter presenter) return;
        // The owner relationship orders the two windows within the same z-order band.
        bool topmost = IsDocked || settings.AlwaysOnTop;
        if (presenter.IsAlwaysOnTop != topmost) presenter.IsAlwaysOnTop = topmost;
    }

    private void ApplySettingsTheme(Window window, Panel surface)
    {
        surface.RequestedTheme = root.RequestedTheme;
        if (window.SystemBackdrop is WidgetAcrylicBackdrop acrylic)
            acrylic.SetTheme(surface.RequestedTheme);
        surface.Background = root.Background;
        var titleBar = window.AppWindow.TitleBar;
        titleBar.ButtonForegroundColor = PrimaryText.Color;
        titleBar.ButtonInactiveForegroundColor = SecondaryText.Color;
    }

    private void UpdateSettingsStatus()
    {
        if (settingsStatus is null) return;
        settingsStatus.Text = settingsError ?? "";
        settingsStatus.Visibility = settingsStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AttachSectionTransition(Expander section, StackPanel body, List<Expander> sections)
    {
        var reveal = new Border { Child = body, Visibility = Visibility.Collapsed };
        section.Content = reveal;
        section.Template = (ControlTemplate)Application.Current.Resources["SettingsExpanderTemplate"];
        Storyboard? transition = null;

        void Finish()
        {
            transition?.Stop();
            transition = null;
            body.Height = double.NaN;
            reveal.Height = double.NaN;
            reveal.Visibility = section.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
        }

        section.RegisterPropertyChangedCallback(Expander.IsExpandedProperty, (_, _) =>
        {
            bool opening = section.IsExpanded;
            if (opening)
                foreach (var other in sections)
                    if (other != section && other.IsExpanded) other.IsExpanded = false;

            double from = reveal.Visibility == Visibility.Visible ? reveal.ActualHeight : 0;
            transition?.Stop();
            transition = null;
            reveal.IsHitTestVisible = opening;
            if (!section.IsLoaded || section.ActualWidth <= 0 || !systemSettings.AnimationsEnabled)
            {
                Finish();
                return;
            }

            // Measure once at the final width. Both sections use the same easing and
            // start from their current height, including when a click reverses a transition.
            reveal.Visibility = Visibility.Visible;
            reveal.Height = from;
            body.Height = double.NaN;
            body.Measure(new(section.ActualWidth, double.PositiveInfinity));
            body.Height = body.DesiredSize.Height;
            var height = new DoubleAnimation
            {
                From = from, To = opening ? body.Height : 0,
                Duration = TimeSpan.FromMilliseconds(175),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(height, reveal);
            Storyboard.SetTargetProperty(height, nameof(FrameworkElement.Height));
            var animation = new Storyboard();
            animation.Children.Add(height);
            animation.Completed += (_, _) => { if (transition == animation) Finish(); };
            transition = animation;
            animation.Begin();
        });
        section.Unloaded += (_, _) => Finish();
    }

    private void UpdateSettings(Action<WidgetSettings> edit)
    {
        var previous = settings;
        var next = previous.Copy();
        edit(next);
        next.Validate();
        if (next.WindowOpacityPercent != previous.WindowOpacityPercent)
            ApplyOpacity(next.WindowOpacityPercent);

        settings = next;
        ApplyTokenHistorySettings(previous);
        settingsWriter.Queue(next);
        ApplyTaskbarVisibility();
        ApplyTopmost();
        if (next.BigSize != previous.BigSize || next.LabelPosition != previous.LabelPosition)
            fitHeight = true;
        ApplySize();
        CheckAlerts();
        if (next.CodexPath != previous.CodexPath || next.TimeZoneId != previous.TimeZoneId)
            _ = RefreshAsync();
    }

    private static async Task AddStartupPreferenceAsync(StackPanel content)
    {
        var startup = Switch("Start on sign-in", false);
        startup.IsEnabled = false;
        var hint = Text("Available with the MSIX installation.", 12);
        content.Children.Add(SettingsRow("Start on sign-in", startup));
        content.Children.Add(hint);

        StartupTask task;
        try { task = await StartupTask.GetAsync(StartupTaskId); }
        catch (Exception error)
        {
            Diagnostics.Record("startup.unavailable", error.GetType().Name);
            const string runPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
            const string valueName = "OpenAIUsage";
            string? executable = Environment.ProcessPath;
            if (string.IsNullOrEmpty(executable) || Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                hint.Text = "Startup is unavailable when running through dotnet.";
                return;
            }
            string command = "\"" + executable + "\"";
            bool registered;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runPath);
                registered = string.Equals(key?.GetValue(valueName) as string, command, StringComparison.OrdinalIgnoreCase);
                using var approved = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
                var approval = approved?.GetValue(valueName) as byte[];
                bool disabledByUser = registered && approval is { Length: > 0 } && (approval[0] & 1) != 0;
                startup.IsOn = registered && !disabledByUser;
                startup.IsEnabled = !disabledByUser;
                hint.Text = disabledByUser ? "Re-enable OpenAI Usage in Windows Settings > Apps > Startup." : "";
            }
            catch (Exception registryError) { hint.Text = "Could not read the Windows startup setting."; Diagnostics.Record("startup.failed", registryError.GetType().Name); return; }
            bool updatingStartup = false;
            startup.Toggled += (_, _) =>
            {
                if (updatingStartup) return;
                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runPath);
                    if (startup.IsOn == true) key.SetValue(valueName, command);
                    else key.DeleteValue(valueName, false);
                    registered = startup.IsOn;
                    hint.Text = "";
                }
                catch (Exception registryError)
                {
                    updatingStartup = true;
                    startup.IsOn = registered;
                    updatingStartup = false;
                    hint.Text = "Could not change the Windows startup setting.";
                    Diagnostics.Record("startup.failed", registryError.GetType().Name);
                }
            };
            return;
        }

        void ShowState(StartupTaskState state)
        {
            startup.IsOn = state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
            startup.IsEnabled = state is StartupTaskState.Enabled or StartupTaskState.Disabled;
            hint.Text = state switch
            {
                StartupTaskState.DisabledByUser => "Re-enable OpenAI Usage in Windows Settings > Apps > Startup.",
                StartupTaskState.DisabledByPolicy or StartupTaskState.EnabledByPolicy => "Managed by Windows policy.",
                _ => ""
            };
        }

        ShowState(task.State);
        startup.Toggled += async (_, _) =>
        {
            if (!startup.IsEnabled) return;
            startup.IsEnabled = false;
            var state = task.State;
            try
            {
                if (startup.IsOn == true && state == StartupTaskState.Disabled)
                    state = await task.RequestEnableAsync();
                else if (startup.IsOn == false && state == StartupTaskState.Enabled)
                {
                    task.Disable();
                    state = task.State;
                }
                ShowState(state);
            }
            catch (Exception error)
            {
                ShowState(state);
                hint.Text = "Could not change the Windows startup setting.";
                Diagnostics.Record("startup.failed", error.GetType().Name);
            }
        };
    }

    private async Task ShowSettingsAsync()
    {
        if (exitPending || closed) return;
        if (activeDialog is null && settingsWindow is { } existing)
        {
            SyncOwnedWindowZOrder(existing);
            existing.Activate();
            SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(existing));
            return;
        }
        ShowWindow();
        if (activeDialog is not null) return;
        var window = new Window { Title = "OpenAI Usage · Settings" };
        var executable = new TextBox { Text = settings.CodexPath, MinWidth = 124, MaxWidth = 220 };
        var timezone = new ComboBox { MinWidth = 124, MaxWidth = 240,
            ItemsSource = TimeZoneInfo.GetSystemTimeZones(), DisplayMemberPath = "DisplayName", SelectedValuePath = "Id",
            SelectedValue = settings.TimeZoneId };
        var taskbar = Switch("Show in taskbar", settings.ShowInTaskbar);
        var bigSize = Switch($"Larger widget (+{LargerWidgetPercent}%)", settings.BigSize);
        var opacity = new ComboBox
        {
            ItemsSource = WindowOpacityOptions.Select(percent => $"{percent}%").ToArray(),
            SelectedIndex = Array.IndexOf(WindowOpacityOptions, settings.WindowOpacityPercent)
        };
        (string Id, string Text)[] labelPositions = [("above", "Above values"), ("below", "Below values"), ("hidden", "Hidden")];
        var labelPosition = new ComboBox
        {
            ItemsSource = labelPositions.Select(position => position.Text).ToArray(),
            SelectedIndex = Math.Max(0, Array.FindIndex(labelPositions, position => position.Id == settings.LabelPosition))
        };
        var fontChoices = LabelFonts.Installed.Select(name => new LabelFontChoice(name))
            .Prepend(new LabelFontChoice(null)).ToArray();
        var selectedFont = LabelFonts.Resolve(settings.LabelFontFamily);
        var labelFont = new ComboBox
        {
            MinWidth = 150, MaxWidth = 240, IsTextSearchEnabled = true,
            ItemTemplate = (DataTemplate)Application.Current.Resources["LabelFontItem"],
            ItemsSource = fontChoices,
            SelectedIndex = Array.FindIndex(fontChoices, choice => choice.Name == selectedFont)
        };
        var alert50 = Switch("50% remaining", settings.Alert50);
        var alert20 = Switch("20% remaining", settings.Alert20);
        var alert5 = Switch("5% remaining", settings.Alert5);
        var alertSound = Switch("Play a sound for alerts", settings.AlertSound);
        int[] sampleChoices = [3, 5, 10];
        var tokenSampling = new ComboBox
        {
            ItemsSource = sampleChoices.Select(minutes => $"{minutes} min").ToArray(),
            SelectedIndex = Array.IndexOf(sampleChoices, settings.TokenSampleMinutes)
        };
        var spikeAlerts = Switch("Token spike alerts", settings.TokenSpikeAlerts);
        var creditsThreshold = new TextBox
        {
            PlaceholderText = "Example: 1000",
            Text = settings.CreditsAlertThreshold?.ToString(CultureInfo.CurrentCulture) ?? "",
            MinWidth = 124
        };
        var thresholdError = Text("Enter a whole number from 0 to 2147483647.", 12);
        thresholdError.Foreground = WarningText;
        thresholdError.Visibility = Visibility.Collapsed;
        var pathError = Text("Choose a Codex executable.", 12);
        pathError.Foreground = WarningText;
        pathError.Visibility = Visibility.Collapsed;

        var content = new StackPanel { Spacing = 6, Padding = new(0, 4, 12, 8) };
        var sections = new List<Expander>();

        StackPanel Section(string title, string subtitle, string icon)
        {
            var headerText = new StackPanel { Spacing = 2 };
            headerText.Children.Add(Text(title, 15, true));
            var description = Text(subtitle, 12);
            description.Foreground = SecondaryText;
            headerText.Children.Add(description);
            var headerContent = new Grid { ColumnSpacing = 12 };
            headerContent.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            headerContent.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            headerContent.Children.Add(new FontIcon { Glyph = icon, FontSize = 16 });
            Grid.SetColumn(headerText, 1);
            headerContent.Children.Add(headerText);
            var body = new StackPanel { Spacing = 10, Padding = new(16), VerticalAlignment = VerticalAlignment.Top };
            var expander = new Expander
            {
                Header = headerContent, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(expander, title);
            AttachSectionTransition(expander, body, sections);
            sections.Add(expander);
            content.Children.Add(expander);
            return body;
        }

        var appearance = Section("Appearance", "Label position and font, size and opacity", "\uE790");
        appearance.Children.Add(SettingsRow("Field labels", labelPosition));
        appearance.Children.Add(SettingsRow("Label font", labelFont));
        appearance.Children.Add(SettingsRow($"Larger widget (+{LargerWidgetPercent}%)", bigSize));
        appearance.Children.Add(SettingsRow("Window opacity", opacity));
        sections[0].IsExpanded = true;

        var fields = Section("Widget fields", "Choose which fields to show and drag to reorder", "\uE8FD");

        var notifications = Section("Alerts", "Quota and credit thresholds", "\uE7ED");
        notifications.Children.Add(SettingsRow("50% remaining", alert50));
        notifications.Children.Add(SettingsRow("20% remaining", alert20));
        notifications.Children.Add(SettingsRow("5% remaining", alert5));
        notifications.Children.Add(SettingsRow("Play a sound for alerts", alertSound));
        notifications.Children.Add(SettingsRow("Credit alert threshold", creditsThreshold,
            "Alert me when my balance falls to this amount or less. Leave blank to turn off."));
        notifications.Children.Add(thresholdError);

        var tokenHistory = Section("Token history", "Local sampling and activity alerts", "\uE9D2");
        tokenHistory.Children.Add(SettingsRow("Sampling interval", tokenSampling,
            "The chart and spike alerts use this interval. The 7- and 30-day views show daily totals."));
        tokenHistory.Children.Add(SettingsRow("Token spike alerts", spikeAlerts,
            "Show an alert when a completed interval reaches at least three times the usual activity on this PC."));

        var connection = Section("Codex connection", "Executable and time zone", "\uE753");
        connection.Children.Add(SettingsRow("Codex executable", executable, "Uses your existing Codex ChatGPT sign-in."));
        connection.Children.Add(pathError);
        connection.Children.Add(SettingsRow("Time zone", timezone));

        var desktop = Section("Desktop", "Taskbar visibility and startup", "\uE7F8");
        desktop.Children.Add(SettingsRow("Show in taskbar", taskbar));

        var feedback = new StackPanel { Spacing = 4 };
        var error = Text("", 12);
        error.Foreground = WarningText;
        error.Visibility = Visibility.Collapsed;
        feedback.Children.Add(error);
        var saveStatus = Text("", 12);
        saveStatus.Foreground = WarningText;
        feedback.Children.Add(saveStatus);
        settingsStatus = saveStatus;
        UpdateSettingsStatus();
        void Apply(Action<WidgetSettings> edit)
        {
            try
            {
                UpdateSettings(edit);
                error.Text = "";
            }
            catch (Exception ex) { error.Text = ex.Message; }
            error.Visibility = error.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        creditsThreshold.TextChanged += (_, _) =>
        {
            string input = creditsThreshold.Text.Trim();
            int? creditLimit = null;
            if (input.Length > 0)
            {
                if (!int.TryParse(input, NumberStyles.None, CultureInfo.CurrentCulture, out int value))
                {
                    thresholdError.Visibility = Visibility.Visible;
                    return;
                }
                creditLimit = value;
            }
            thresholdError.Visibility = Visibility.Collapsed;
            if (creditLimit != settings.CreditsAlertThreshold)
                Apply(next => next.CreditsAlertThreshold = creditLimit);
        };
        executable.TextChanged += (_, _) =>
        {
            string path = executable.Text.Trim();
            pathError.Visibility = path.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (path.Length > 0 && path != settings.CodexPath)
                Apply(next => next.CodexPath = path);
        };
        timezone.SelectionChanged += (_, _) =>
        {
            if (timezone.SelectedValue is string zone && zone != settings.TimeZoneId)
                Apply(next => next.TimeZoneId = zone);
        };
        opacity.SelectionChanged += (_, _) =>
        {
            if (opacity.SelectedIndex >= 0)
                Apply(next => next.WindowOpacityPercent = WindowOpacityOptions[opacity.SelectedIndex]);
        };
        tokenSampling.SelectionChanged += (_, _) =>
        {
            if (tokenSampling.SelectedIndex >= 0)
                Apply(next => next.TokenSampleMinutes = sampleChoices[tokenSampling.SelectedIndex]);
        };
        labelPosition.SelectionChanged += (_, _) =>
        {
            if (labelPosition.SelectedIndex >= 0)
                Apply(next => next.LabelPosition = labelPositions[labelPosition.SelectedIndex].Id);
        };
        labelFont.SelectionChanged += (_, _) =>
        {
            if (labelFont.SelectedItem is LabelFontChoice choice && choice.Name != settings.LabelFontFamily)
                Apply(next => next.LabelFontFamily = choice.Name);
        };
        void BindCheck(ToggleSwitch control, Action<WidgetSettings, bool> edit) =>
            control.Toggled += (_, _) => Apply(next => edit(next, control.IsOn));
        BindCheck(taskbar, (next, value) => next.ShowInTaskbar = value);
        BindCheck(bigSize, (next, value) => next.BigSize = value);
        BindCheck(alert50, (next, value) => next.Alert50 = value);
        BindCheck(alert20, (next, value) => next.Alert20 = value);
        BindCheck(alert5, (next, value) => next.Alert5 = value);
        BindCheck(alertSound, (next, value) => next.AlertSound = value);
        BindCheck(spikeAlerts, (next, value) => next.TokenSpikeAlerts = value);
        fields.Children.Add(BuildModuleList(Apply));
        var surface = new Grid { RowSpacing = 8 };
        surface.RowDefinitions.Add(new() { Height = new(44) });
        surface.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        surface.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var titleBar = new Grid { Padding = new(24, 0, 0, 0) };
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        heading.Children.Add(Logo(22));
        heading.Children.Add(Text(window.Title, 15, true));
        titleBar.Children.Add(heading);
        surface.Children.Add(titleBar);

        var scroll = new ScrollViewer
        {
            Content = content, Margin = new(24, 0, 16, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(scroll, 1);
        surface.Children.Add(scroll);

        var done = new Button { Content = "Done", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 88 };
        done.Click += (_, _) => window.Close();
        feedback.Children.Add(done);
        feedback.Margin = new(24, 0, 24, 16);
        Grid.SetRow(feedback, 2);
        surface.Children.Add(feedback);
        surface.KeyDown += (_, args) =>
        {
            if (args.Key != global::Windows.System.VirtualKey.Escape || args.Handled) return;
            args.Handled = true;
            window.Close();
        };

        window.Content = surface;
        if (WidgetAcrylicBackdrop.IsSupported) window.SystemBackdrop = new WidgetAcrylicBackdrop(root.RequestedTheme);
        window.ExtendsContentIntoTitleBar = true;
        window.SetTitleBar(titleBar);
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Branding", "app-icon.ico"));
        window.AppWindow.IsShownInSwitchers = false;
        window.AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        window.AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        ApplySettingsTheme(window, surface);
        double dpi = root.XamlRoot?.RasterizationScale ?? 1;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = true;
            presenter.IsResizable = true;
            presenter.PreferredMinimumWidth = Math.Min(area.Width, (int)Math.Ceiling(480 * dpi));
            presenter.PreferredMinimumHeight = Math.Min(area.Height, (int)Math.Ceiling(320 * dpi));
        }
        SetOwnerFor(window);
        int width = Math.Min((int)Math.Round(660 * dpi), (int)(area.Width * .94));
        int height = Math.Min((int)Math.Round(800 * dpi), (int)(area.Height * .94));
        window.AppWindow.MoveAndResize(new(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        settingsWindow = window;
        SyncOwnedWindowZOrder(window);
        window.Closed += (_, _) =>
        {
            settingsWindow = null;
            settingsStatus = null;
            refreshFieldList = null;
            voucherDetails = null;
        };
        window.Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
        await AddStartupPreferenceAsync(desktop);
    }

    private static Grid SettingsRow(string title, Control input, string? subtitle = null)
    {
        var row = new Grid { ColumnSpacing = 12, MinHeight = 34 };
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var labels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(Text(title, 14));
        if (subtitle is not null)
        {
            var description = Text(subtitle, 12);
            description.Foreground = SecondaryText;
            labels.Children.Add(description);
        }
        if (input is ToggleSwitch toggle)
            toggle.OffContent = toggle.OnContent = "";
        input.HorizontalAlignment = HorizontalAlignment.Right;
        input.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(input, title);
        row.Children.Add(labels);
        Grid.SetColumn(input, 1);
        row.Children.Add(input);
        return row;
    }

    private static ToggleSwitch Switch(string label, bool isOn)
    {
        var control = new ToggleSwitch { OnContent = label, OffContent = label, IsOn = isOn, MinWidth = 0 };
        AutomationProperties.SetName(control, label);
        return control;
    }

    private ListView BuildModuleList(Action<Action<WidgetSettings>> apply)
    {
        ListViewItem BuildItem(Module module)
        {
            var toggle = Switch(module.Label, ModuleEnabled(module.Key));
            AutomationProperties.SetAutomationId(toggle, $"{module.Key}-visibility");
            toggle.OnContent = toggle.OffContent = "";
            toggle.HorizontalAlignment = HorizontalAlignment.Right;
            toggle.VerticalAlignment = VerticalAlignment.Center;
            bool syncingBudget = false;
            toggle.Toggled += (_, _) =>
            {
                if (syncingBudget) return;
                apply(next =>
                {
                    switch (module.Key)
                    {
                        case "credits": next.ShowCredits = toggle.IsOn; break;
                        case "vouchers": next.ShowAvailableResets = toggle.IsOn; break;
                        default:
                            if (module.Key == "forecast") next.ShowEstimatedTime = toggle.IsOn;
                            var hidden = (next.HiddenFields ?? []).Where(key => key != module.Key);
                            next.HiddenFields = toggle.IsOn ? hidden.ToArray() : hidden.Append(module.Key).ToArray();
                            break;
                    }
                });
            };
            var grip = Text("⠿", 23);
            grip.VerticalAlignment = VerticalAlignment.Center;
            grip.Foreground = SecondaryText;
            ToolTipService.SetToolTip(grip, "Drag to move " + module.Label);
            var description = Text(module.Description, 12);
            description.Foreground = SecondaryText;
            if (module.Key == "vouchers")
            {
                voucherDetails = description;
                UpdateVoucherExpiry(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            var fields = new StackPanel { Spacing = 2, Children = { Text(module.Label, 14), description } };
            if (module.Key == CreditPercentageTile.FieldKey)
            {
                var budget = new TextBox
                {
                    Text = settings.CreditBudget?.ToString(CultureInfo.CurrentCulture) ?? "",
                    PlaceholderText = "Enter credit budget", Width = 190, Margin = new(0, 4, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                AutomationProperties.SetName(budget, "Credit budget");
                var invalid = Text("Enter a whole number above zero or leave blank.", 12);
                invalid.Foreground = WarningText;
                invalid.Visibility = Visibility.Collapsed;
                toggle.IsEnabled = settings.CreditBudget.HasValue;
                budget.TextChanged += (_, _) =>
                {
                    string input = budget.Text.Trim();
                    int? value = null;
                    if (input.Length > 0)
                    {
                        if (!int.TryParse(input, NumberStyles.None, CultureInfo.CurrentCulture, out int amount) || amount <= 0)
                        {
                            invalid.Visibility = Visibility.Visible;
                            return;
                        }
                        value = amount;
                    }
                    invalid.Visibility = Visibility.Collapsed;
                    if (settings.CreditBudget == value) return;
                    apply(next => next.CreditBudget = value);
                    syncingBudget = true;
                    toggle.IsEnabled = settings.CreditBudget.HasValue;
                    toggle.IsOn = ModuleEnabled(module.Key);
                    syncingBudget = false;
                };
                fields.Children.Add(budget);
                fields.Children.Add(invalid);
            }
            var row = new Grid { ColumnSpacing = 12, Padding = new(0, 6, 0, 6) };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(grip);
            Grid.SetColumn(fields, 1);
            row.Children.Add(fields);
            Grid.SetColumn(toggle, 2);
            row.Children.Add(toggle);
            var item = new ListViewItem
            {
                Content = row, Tag = module.Key,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(item, module.Label);
            return item;
        }

        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.None, CanDragItems = true,
            CanReorderItems = true, AllowDrop = true, MinHeight = 0
        };
        ScrollViewer.SetVerticalScrollMode(list, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, "Widget module order");
        refreshFieldList = AttachRows;
        AttachRows();
        return list;

        void AttachRows()
        {
            var items = new ObservableCollection<ListViewItem>(OrderedModules().Select(BuildItem));
            list.ItemsSource = items;
            items.CollectionChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (closed || list.ItemsSource != items || items.Count != modules.Length) return;
                string[] order = items.Select(item => (string)item.Tag).ToArray();
                if (order.SequenceEqual(OrderedModules().Select(module => module.Key))) return;
                apply(next => next.FieldOrder = order);
                // Discard the displaced WinUI drag container and render fresh rows in the new order.
                AttachRows();
            });
        }
    }
}
