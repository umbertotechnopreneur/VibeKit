using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Text;

namespace OpenAIUsage.Windows;

internal sealed partial class TokenHistoryWindow : Window
{
    private readonly TextBlock interval = Caption("");
    private readonly TextBlock status = Caption("");
    private readonly NixieNumber sample = new(9, 36), total = new(9, 36), peak = new(9, 36);
    private readonly TokenPaper paper = new();
    private readonly Grid body = new() { Padding = new(18, 12, 18, 10), RowSpacing = 11, MinWidth = 590, MinHeight = 490 };
    private readonly Ellipse lamp = new() { Width = 11, Height = 11, StrokeThickness = 1.3, Stroke = new SolidColorBrush(Colors.Black) };
    private readonly SelectorBar mode = Selector("Token counts", "All tokens", "Excl. cache");
    private readonly SelectorBar range = Selector("History period", "1 h", "6 h", "24 h");
    private LocalTokenHistory? history;
    private TimeZoneInfo zone = TimeZoneInfo.Local;
    private string notice = "";
    private int hours;
    private double lastScale;
    private NixieReadouts? sprites;
    private bool ExcludeCache => mode.SelectedItem == mode.Items[1];

    public TokenHistoryWindow(Action details, int initialHours, bool excludeCache, Action<int, bool> changeView)
    {
        Title = "OpenAI Usage · Token history";
        hours = initialHours;
        mode.SelectedItem = mode.Items[excludeCache ? 1 : 0];
        range.SelectedItem = range.Items[hours == 1 ? 0 : hours == 6 ? 1 : 2];
        body.RequestedTheme = ElementTheme.Dark;
        body.Background = TokenPaper.Shading(false, (0, 0x34302B), (.48, 0x211F1C), (1, 0x19191A));
        for (int i = 0; i < 5; i++)
            body.RowDefinitions.Add(new() { Height = i == 2 ? new(1, GridUnitType.Star) : GridLength.Auto });

        var tools = new Grid { ColumnSpacing = 10 };
        tools.ColumnDefinitions.Add(new());
        tools.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        tools.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var origin = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Spacing = 7, Children = { lamp, Caption("Codex · This PC") }
        };
        ToolTipService.SetToolTip(origin, "All local Codex sessions in this profile, including archived sessions. Counts may span accounts.");
        tools.Children.Add(origin);
        AddSwitch(mode, 1);
        AddSwitch(range, 2);
        body.Children.Add(tools);
        var numbers = new Grid { ColumnSpacing = 16 };
        AddMeter(0, interval, sample);
        AddMeter(1, Caption("Period total"), total);
        AddMeter(2, Caption("Peak / 10 min"), peak);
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
        var speed = Caption("Paper speed  ·  10 min / sample");
        speed.FontSize = 12;
        speed.FontWeight = FontWeights.SemiBold;
        Grid.SetColumn(speed, 1);
        stamp.Children.Add(speed);
        Grid.SetRow(stamp, 3);
        body.Children.Add(stamp);
        var footer = new Grid { ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new());
        footer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var button = new Button { Content = "Token sources" };
        button.Click += (_, _) => details();
        footer.Children.Add(button);
        var note = Caption("All values are indicative.");
        note.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(note, 1);
        footer.Children.Add(note);
        var link = MainWindow.OfficialUsageLink();
        Grid.SetColumn(link, 2);
        footer.Children.Add(link);
        Grid.SetRow(footer, 4);
        body.Children.Add(footer);
        var scroll = new ScrollViewer
        {
            Content = body, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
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
            changeView(hours, ExcludeCache);
            Draw();
        };
        range.SelectionChanged += (_, _) =>
        {
            hours = range.SelectedItem == range.Items[0] ? 1 : range.SelectedItem == range.Items[1] ? 6 : 24;
            changeView(hours, ExcludeCache);
            Draw();
        };
        paper.Selected += (label, value) =>
        {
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
            if (display is not null) display.Changed -= OnRootChanged;
        };

        void AddMeter(int column, TextBlock caption, NixieNumber digits)
        {
            numbers.ColumnDefinitions.Add(new());
            var panel = new StackPanel { Spacing = 5, Children = { caption, digits } };
            Grid.SetColumn(panel, column);
            numbers.Children.Add(panel);
        }

        void AddSwitch(SelectorBar selector, int column)
        {
            var housing = new Border
            {
                Background = new SolidColorBrush(ColorHelper.FromArgb(255, 17, 18, 21)),
                BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 71, 71, 76)),
                BorderThickness = new(1), CornerRadius = new(7), Child = selector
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

    internal void Present(LocalTokenHistory? snapshot, TimeZoneInfo reportingZone, string message)
    {
        if (snapshot == history && zone.Id == reportingZone.Id && notice == message) return;
        history = snapshot;
        zone = reportingZone;
        notice = message;
        Draw();
    }

    private void Draw()
    {
        if (sprites is null) return;
        lamp.Fill = history is null ? new SolidColorBrush(Colors.Gray) : history.Partial
            ? new SolidColorBrush(Colors.Orange)
            : TokenPaper.Shading(false, (0, 0xD0FFEB), (.45, 0x45DEA2), (1, 0x007E52));
        int count = hours * 60 / LocalTokenHistory.Minutes;
        var values = history is null ? new long?[count] :
            history.Intervals[^count..].Select(x => x?.Value(ExcludeCache)).ToArray();
        long? high = values.Max();
        long? sum = high.HasValue ? values.Sum() : null;
        total.Set(sprites, "Period total", sum);
        peak.Set(sprites, "Peak per 10 minutes", high);
        paper.Set(values, history?.Through, zone, ExcludeCache);
        string coverage = "";
        if (history is not null)
        {
            var start = TimeZoneInfo.ConvertTime(history.Through.AddHours(-hours), zone);
            var end = TimeZoneInfo.ConvertTime(history.Through, zone);
            string dates = start.Date == end.Date ? $"{end:dd MMM yyyy}" : $"{start:dd MMM} – {end:dd MMM yyyy}";
            coverage = $"{dates}  ·  UTC{end:zzz}  ·  Through {end:HH:mm}  ·  All local sessions";
        }
        string warning = notice.Length > 0 ? notice : high is null ? "No token events recorded for this period." : "";
        status.Text = string.Join("  ·  ", new[] { coverage, warning }.Where(x => x.Length > 0));
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 221, 216, 204))
    };

    private static SelectorBar Selector(string name, params string[] items)
    {
        var selector = new SelectorBar();
        foreach (string item in items) selector.Items.Add(new SelectorBarItem { Text = item });
        selector.SelectedItem = selector.Items[0];
        AutomationProperties.SetName(selector, name);
        return selector;
    }
}
