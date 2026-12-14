using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Text;
using System.Globalization;
using System.Text;
using global::Windows.Storage;
using global::Windows.Storage.Pickers;

namespace OpenAIUsage.Windows;

internal sealed partial class TokenHistoryWindow : Window
{
    private readonly TextBlock interval = Caption("");
    private readonly TextBlock status = Caption("");
    private readonly TextBlock speed = Caption(""), peakLabel = Caption("");
    private readonly TextBlock exportStatus = Caption("");
    private readonly Button export = new() { Content = "Export CSV", IsEnabled = false };
    private readonly NixieNumber sample = new(9, 36), total = new(9, 36), peak = new(9, 36);
    private readonly Viewbox daysRecorded = new() { Height = 36, StretchDirection = StretchDirection.DownOnly };
    private readonly Grid numbers = new() { ColumnSpacing = 16 };
    private readonly Grid workspace = new();
    private readonly TokenIntervalPane pane = new();
    private readonly TokenPaper paper = new();
    private readonly Grid body = new() { Padding = new(18, 12, 18, 10), RowSpacing = 11, MinWidth = 590, MinHeight = 490 };
    private readonly Ellipse lamp = new() { Width = 11, Height = 11, StrokeThickness = 1.3, Stroke = new SolidColorBrush(Colors.Black) };
    private readonly RadioButtons mode = Segments("Token counts", "All tokens", "Excl. cache");
    private readonly RadioButtons range = Segments("History period", "1 h", "6 h", "24 h", "7 d", "30 d");
    private static readonly int[] Durations = [1, 6, 24, 168, 720];
    private readonly Action<int, bool> viewChanged;
    private LocalTokenHistory? history;
    private TimeZoneInfo zone = TimeZoneInfo.Local;
    private string notice = "";
    private int hours;
    private int minutes = 10;
    private bool changingView, exporting, hasSamples, closed;
    private (DateTimeOffset Start, int Minutes)? requestedInterval;
    private bool Daily => hours >= 168;
    private double lastScale;
    private NixieReadouts? sprites;
    private bool ExcludeCache => mode.SelectedIndex == 1;

    public TokenHistoryWindow(Action details, int initialHours, bool excludeCache, Action<int, bool> changeView)
    {
        Title = "OpenAI Usage · Token history";
        viewChanged = changeView;
        hours = Durations.Contains(initialHours) ? initialHours : 6;
        mode.SelectedIndex = excludeCache ? 1 : 0;
        range.SelectedIndex = Array.IndexOf(Durations, hours);
        body.RequestedTheme = ElementTheme.Dark;
        body.Background = TokenPaper.Shading(false, (0, 0x34302B), (.48, 0x211F1C), (1, 0x19191A));
        for (int i = 0; i < 6; i++)
            body.RowDefinitions.Add(new() { Height = i == 2 ? new(1, GridUnitType.Star) : GridLength.Auto });

        var tools = new Grid { ColumnSpacing = 10 };
        tools.ColumnDefinitions.Add(new());
        tools.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        tools.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        tools.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var source = Caption("Codex · This PC");
        var origin = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Spacing = 7, Children = { lamp, source }
        };
        ToolTipService.SetToolTip(origin, "All local Codex sessions in this profile, including archived sessions. Counts may span accounts.");
        tools.Children.Add(origin);
        AddSwitch(mode, 1);
        AddSwitch(range, 2);
        body.Children.Add(tools);
        AddMeter(0, interval, new Grid { Children = { sample, daysRecorded } });
        AddMeter(1, Caption("Period total"), total);
        AddMeter(2, peakLabel, peak);
        Grid.SetRow(numbers, 1);
        body.Children.Add(numbers);
        Grid.SetRow(paper, 2);
        body.Children.Add(paper);
        status.FontSize = 12;
        status.TextWrapping = TextWrapping.Wrap;
        status.HorizontalAlignment = HorizontalAlignment.Left;
        var stamp = new Grid { ColumnSpacing = 10 };
        stamp.ColumnDefinitions.Add(new());
        stamp.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        stamp.Children.Add(status);
        speed.FontSize = 12;
        speed.FontWeight = FontWeights.SemiBold;
        Grid.SetColumn(speed, 1);
        stamp.Children.Add(speed);
        Grid.SetRow(stamp, 3);
        body.Children.Add(stamp);
        var footer = new Grid { ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new());
        footer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var button = new Button { Content = "Token sources" };
        button.Click += (_, _) => details();
        footer.Children.Add(button);
        AutomationProperties.SetName(export, "Export the selected period to a CSV file");
        ToolTipService.SetToolTip(export, "Export local token totals only. No project names or conversation text.");
        export.Click += ExportCsv;
        Grid.SetColumn(export, 3);
        tools.Children.Add(export);
        body.SizeChanged += (_, e) =>
        {
            source.Text = e.NewSize.Width < 655 ? "This PC" : "Codex · This PC";
            var destination = e.NewSize.Width < 775 ? footer : tools;
            if (export.Parent == destination) return;
            (export.Parent as Grid)?.Children.Remove(export);
            Grid.SetColumn(export, destination == tools ? 3 : 1);
            destination.Children.Add(export);
        };
        var note = Caption("All values are indicative.");
        note.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(note, 2);
        footer.Children.Add(note);
        var link = MainWindow.OfficialUsageLink();
        Grid.SetColumn(link, 3);
        footer.Children.Add(link);
        Grid.SetRow(footer, 4);
        body.Children.Add(footer);
        exportStatus.Visibility = Visibility.Collapsed;
        exportStatus.TextWrapping = TextWrapping.Wrap;
        Grid.SetRow(exportStatus, 5);
        body.Children.Add(exportStatus);

        workspace.ColumnDefinitions.Add(new());
        workspace.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        workspace.RowDefinitions.Add(new());
        workspace.RowDefinitions.Add(new() { Height = GridLength.Auto });
        workspace.Children.Add(body);
        pane.Visibility = Visibility.Collapsed;
        pane.Dismiss += paper.ClearPin;
        workspace.Children.Add(pane);
        paper.PinChanged += PresentPane;
        var scroll = new ScrollViewer
        {
            Content = workspace, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
        };
        scroll.SizeChanged += (_, e) =>
        {
            bool side = e.NewSize.Width >= 970;
            Grid.SetColumn(pane, side ? 1 : 0);
            Grid.SetRow(pane, side ? 0 : 1);
            pane.Width = side ? Math.Clamp(e.NewSize.Width * .35, 340, 440) : double.NaN;
            pane.Height = side ? double.NaN : 300;
            pane.Margin = side ? new(0, 12, 12, 12) : new(18, 0, 18, 12);
        };
        var shell = new Grid { RequestedTheme = ElementTheme.Dark, Background = new SolidColorBrush(ColorHelper.FromArgb(255, 29, 29, 31)) };
        shell.RowDefinitions.Add(new() { Height = new(40) });
        shell.RowDefinitions.Add(new());
        var bar = BuildTitleBar();
        shell.Children.Add(bar);
        Grid.SetRow(scroll, 1);
        shell.Children.Add(scroll);
        Content = shell;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(bar);
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = Colors.White;
        AppWindow.TitleBar.ButtonInactiveForegroundColor = Colors.Silver;

        mode.SelectionChanged += (_, _) =>
        {
            if (changingView || mode.SelectedIndex < 0 || (requestedInterval.HasValue && !ExcludeCache)) return;
            requestedInterval = null;
            changeView(hours, ExcludeCache);
            Draw();
        };
        range.SelectionChanged += (_, _) =>
        {
            if (changingView || range.SelectedIndex < 0 || hours == Durations[range.SelectedIndex]) return;
            requestedInterval = null;
            hours = Durations[range.SelectedIndex];
            changeView(hours, ExcludeCache);
            Draw();
        };
        paper.Selected += (label, value) =>
        {
            if (Daily) return;
            interval.Text = label;
            if (sprites is not null) sample.Set(sprites, label, value);
        };
        XamlRoot? display = null;
        body.Loaded += (_, _) =>
        {
            if (display is not null) display.Changed -= OnRootChanged;
            display = body.XamlRoot;
            display.Changed += OnRootChanged;
            UpdateSprites();
        };
        Closed += (_, _) =>
        {
            closed = true;
            if (display is not null) display.Changed -= OnRootChanged;
        };

        void AddMeter(int column, TextBlock caption, FrameworkElement digits)
        {
            numbers.ColumnDefinitions.Add(new());
            var panel = new StackPanel { Spacing = 5, Children = { caption, digits } };
            Grid.SetColumn(panel, column);
            numbers.Children.Add(panel);
        }

        void AddSwitch(RadioButtons selector, int column)
        {
            var housing = new Border
            {
                Style = (Style)Application.Current.Resources["TokenHistorySegmentGroupStyle"],
                Child = selector
            };
            Grid.SetColumn(housing, column);
            tools.Children.Add(housing);
        }
    }

    internal static Polyline CreatePulse(Brush stroke) => new()
    {
        Points = new PointCollection { new(0, 9), new(4, 9), new(7, 1), new(12, 17), new(15, 9), new(19, 9) },
        Stroke = stroke, StrokeThickness = 1.45,
        Width = 20, Height = 19, VerticalAlignment = VerticalAlignment.Center
    };

    private static Grid BuildTitleBar()
    {
        var pulse = CreatePulse(new SolidColorBrush(ColorHelper.FromArgb(255, 74, 207, 205)));
        var title = Caption("Token history");
        title.Foreground = new SolidColorBrush(Colors.White);
        title.FontWeight = FontWeights.SemiBold;
        var row = new StackPanel
        {
            Margin = new(16, 0, 0, 0), Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { pulse, Caption("OpenAI Usage"), new Border { Width = 1, Height = 15, Background = new SolidColorBrush(Colors.DimGray) }, title }
        };
        return new Grid { Margin = new(0, 0, 146, 0), Children = { row } };
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateSprites();

    private void UpdateSprites()
    {
        if (body.XamlRoot is not { } display) return;
        var scale = display.RasterizationScale;
        if (scale == lastScale) return;
        lastScale = scale;
        sprites = new NixieReadouts(scale, 36);
        Draw();
    }

    internal void Present(LocalTokenHistory? snapshot, TimeZoneInfo reportingZone, string message, int samplingMinutes = 10)
    {
        int nextMinutes = snapshot?.IntervalMinutes ?? samplingMinutes;
        if (snapshot == history && zone.Id == reportingZone.Id && notice == message && minutes == nextMinutes) return;
        history = snapshot;
        zone = reportingZone;
        notice = message;
        minutes = nextMinutes;
        Draw();
    }

    internal void ShowInterval(DateTimeOffset start, int samplingMinutes)
    {
        requestedInterval = (start, samplingMinutes);
        // An alert may precede the first local read. Never substitute the nearest observation.
        double age = ((history?.Through ?? DateTimeOffset.UtcNow) - start).TotalHours;
        SelectHours(age > 6 ? 24 : 6);
        minutes = history?.IntervalMinutes ?? samplingMinutes;
        Draw();
    }

    private void SelectHours(int period)
    {
        changingView = true;
        try
        {
            hours = period;
            mode.SelectedIndex = 0;
            range.SelectedIndex = Array.IndexOf(Durations, hours);
        }
        finally { changingView = false; }
        viewChanged(hours, false);
    }

    private void Draw()
    {
        if (sprites is null) return;
        lamp.Fill = history is null ? new SolidColorBrush(Colors.Gray) : history.Partial
            ? new SolidColorBrush(Colors.Orange)
            : TokenPaper.Shading(false, (0, 0xD0FFEB), (.45, 0x45DEA2), (1, 0x007E52));
        int count = Daily ? hours / 24 : hours * 60 / minutes;
        DateOnly[]? dates = null;
        var values = new long?[count];
        if (Daily)
        {
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(history?.Through ?? DateTimeOffset.UtcNow, zone).DateTime);
            dates = Enumerable.Range(1, count).Select(offset => today.AddDays(offset - count)).ToArray();
            if (history is not null)
                foreach (var day in history.Days)
                {
                    int index = day.Day.DayNumber - dates[0].DayNumber;
                    if (index >= 0 && index < count) values[index] = day.Tokens?.Value(ExcludeCache);
                }
        }
        else if (history is not null)
        {
            int length = Math.Min(count, history.Intervals.Length);
            for (int i = 1; i <= length; i++) values[^i] = history.Intervals[^i]?.Value(ExcludeCache);
        }
        long? high = values.Max();
        long? sum = null;
        string warning = notice;
        try { if (high.HasValue) sum = values.Sum(); }
        catch (OverflowException) { warning = "This period exceeds the supported token count."; }
        total.Set(sprites, "Period total", sum);
        peakLabel.Text = Daily ? "Peak day" : $"Peak / {minutes} min";
        speed.Text = Daily ? "1 day / sample" : $"Paper speed  ·  {minutes} min / sample";
        peak.Set(sprites, peakLabel.Text, high);
        UpdateDaysMeter(values, sprites);
        DateTimeOffset? request = null;
        if (history is not null && requestedInterval is { } target && target.Minutes == minutes && target.Start < history.Through)
        {
            if (target.Start < history.Through.AddHours(-hours) && hours < 24)
            {
                SelectHours(24);
                Draw();
                return;
            }
            request = target.Start;
            requestedInterval = null;
        }
        paper.Set(values, history?.Through, zone, ExcludeCache, minutes, dates, request);
        PresentPane();
        if (request.HasValue && !paper.PinnedStart.HasValue) warning = "Requested interval outside the available history.";
        if (requestedInterval is not null && warning.Length == 0)
            warning = $"Waiting for the requested {requestedInterval.Value.Minutes}-minute interval.";
        string coverage = "";
        if (history is not null)
        {
            var end = TimeZoneInfo.ConvertTime(history.Through, zone);
            var start = dates?[0] ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(history.Through.AddHours(-hours), zone).DateTime);
            string span = start == DateOnly.FromDateTime(end.DateTime) ? $"{end:dd MMM yyyy}" : $"{start:dd MMM} – {end:dd MMM yyyy}";
            coverage = $"{span}  ·  UTC{end:zzz}  ·  Through {end:HH:mm}  ·  All local sessions";
            if (Daily) coverage += "  ·  Today is partial";
        }
        hasSamples = history is not null && high.HasValue;
        export.IsEnabled = !exporting && hasSamples;
        if (warning.Length == 0 && high is null) warning = "No token events recorded for this period.";
        status.Text = string.Join("  ·  ", new[] { coverage, warning }.Where(x => x.Length > 0));
    }

    private void UpdateDaysMeter(long?[] values, NixieReadouts tubes)
    {
        sample.Visibility = Daily ? Visibility.Collapsed : Visibility.Visible;
        daysRecorded.Visibility = Daily ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn((FrameworkElement)numbers.Children[0], Daily ? 2 : 0);
        Grid.SetColumn((FrameworkElement)numbers.Children[1], Daily ? 0 : 1);
        Grid.SetColumn((FrameworkElement)numbers.Children[2], Daily ? 1 : 2);
        if (!Daily) return;
        interval.Text = "Days recorded";
        int recorded = values.Count(v => v.HasValue);
        var amber = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 214, 145));
        var slash = new TextBlock
        {
            Text = "/", Foreground = amber, FontSize = 22, FontFamily = new("Consolas"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        daysRecorded.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                tubes.Display(recorded.ToString(CultureInfo.InvariantCulture), amber, 2),
                new Grid { Children = { tubes.Display(" ", amber), slash } },
                tubes.Display(values.Length.ToString(CultureInfo.InvariantCulture), amber, 2)
            }
        };
        AutomationProperties.SetName(daysRecorded, $"{recorded} of {values.Length} days recorded");
    }

    private void PresentPane()
    {
        bool show = paper.PinnedStart.HasValue && history is not null && !Daily;
        pane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        numbers.Children[2].Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        numbers.ColumnDefinitions[2].Width = show ? new(0) : new(1, GridUnitType.Star);
        if (!show || history is null || paper.PinnedStart is not { } start) return;
        pane.Show(history, start, zone, ExcludeCache);
    }

    private async void ExportCsv(object sender, RoutedEventArgs args)
    {
        if (history is not { } snapshot || exporting) return;
        export.IsEnabled = false;
        exporting = true;
        exportStatus.Visibility = Visibility.Collapsed;
        try
        {
            // Freeze both data and controls before opening the native picker.
            string csv = MakeCsv(snapshot, zone, hours, ExcludeCache);
            var picker = new FileSavePicker
            {
                SuggestedFileName = $"OpenAI-Usage-{(Daily ? $"{hours / 24}d" : $"{hours}h")}-{snapshot.Through.UtcDateTime:yyyyMMdd-HHmm}Z"
            };
            picker.FileTypeChoices.Add("CSV", new List<string> { ".csv" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSaveFileAsync();
            if (file is null || closed) return;
            await FileIO.WriteTextAsync(file, csv);
            if (closed) return;
            exportStatus.Text = $"CSV saved · {file.Name}";
            exportStatus.Visibility = Visibility.Visible;
        }
        catch (Exception e)
        {
            if (closed) return;
            Diagnostics.Record("tokens.export.failed", e.GetType().Name);
            exportStatus.Text = "Could not save the CSV. Choose a writable location and retry.";
            exportStatus.Visibility = Visibility.Visible;
        }
        finally
        {
            exporting = false;
            if (!closed) export.IsEnabled = hasSamples;
        }
    }

    // Numeric columns are integral counts, never compact labels. All other fields are
    // fixed literals or ISO dates; no user-entered project names, paths or session IDs.
    private static string MakeCsv(LocalTokenHistory snapshot, TimeZoneInfo zone, int period, bool excludeCache)
    {
        const string header = "local_day,start_with_offset,end_with_offset,sample,source,through_with_offset,partial,filter,new_input,cached_input,output,all_tokens,excluding_cache,displayed_tokens";
        var csv = new StringBuilder(header).Append("\r\n");
        var through = TimeZoneInfo.ConvertTime(snapshot.Through, zone);
        var today = DateOnly.FromDateTime(through.DateTime);
        if (period >= 168)
        {
            var days = snapshot.Days.ToDictionary(x => x.Day);
            for (int i = period / 24 - 1; i >= 0; i--)
            {
                var date = today.AddDays(-i);
                var found = days.TryGetValue(date, out var day);
                Append(date, "", "", "day", found && day.FromArchive ? "local_archive" : "local_sessions",
                    found ? day.Tokens : null, snapshot.Partial || i == 0);
            }
        }
        else
        {
            int size = snapshot.IntervalMinutes;
            for (int i = period * 60 / size; i > 0; i--)
            {
                var start = snapshot.Through.AddMinutes(-i * size);
                var local = TimeZoneInfo.ConvertTime(start, zone);
                Append(DateOnly.FromDateTime(local.DateTime), Stamp(local), Stamp(TimeZoneInfo.ConvertTime(start.AddMinutes(size), zone)),
                    FormattableString.Invariant($"{size}min"), "local_sessions",
                    i <= snapshot.Intervals.Length ? snapshot.Intervals[^i] : null, snapshot.Partial);
            }
        }
        return csv.ToString();

        static string Stamp(DateTimeOffset instant) => instant.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        void Append(DateOnly date, string start, string end, string sampleType, string source, TokenInterval? count, bool partial)
        {
            string filter = excludeCache ? "excluding_cache" : "all";
            csv.Append(FormattableString.Invariant($"{date:yyyy-MM-dd},{start},{end},{sampleType},{source},{Stamp(through)},{partial},{filter},"));
            csv.Append(FormattableString.Invariant($"{count?.NewInput},{count?.Cached},{count?.Output},{count?.Total},{count?.Value(true)},{count?.Value(excludeCache)}\r\n"));
        }
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 221, 216, 204))
    };

    private static RadioButtons Segments(string name, params string[] items)
    {
        var selector = new RadioButtons { MaxColumns = items.Length };
        selector.Resources["RadioButtonsColumnSpacing"] = 2d;
        selector.Resources["RadioButtonsTopHeaderMargin"] = new Thickness(0);
        var style = (Style)Application.Current.Resources["TokenHistorySegmentStyle"];
        foreach (string item in items)
            selector.Items.Add(new RadioButton { Content = item, Style = style });
        AutomationProperties.SetName(selector, name);
        return selector;
    }
}
