using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenAIUsage.Windows;

/// <summary>Read-only project attribution for one pinned observation in the recorder.</summary>
internal sealed partial class TokenIntervalPane : Grid
{
    private static readonly SolidColorBrush Bright = Green(130, 255, 158);
    private static readonly SolidColorBrush Muted = Green(154, 239, 216);
    private static readonly SolidColorBrush Divider = Green(58, 148, 90);
    private readonly TextBlock timestamp = Label("", 14, mono: true);
    private readonly TextBlock amount = Label("", 22, mono: true);
    private readonly TextBlock caption = Label("", 12);
    private readonly StackPanel records = new();
    private readonly ScrollViewer scroll;
    internal event Action? Dismiss;

    internal TokenIntervalPane()
    {
        RequestedTheme = ElementTheme.Dark;
        Padding = new(14, 12, 14, 12);
        Background = TokenPaper.Shading(false, (0, 0x021408), (.5, 0x031D0B), (1, 0x020D06));
        BorderBrush = Divider;
        BorderThickness = new(1);
        CornerRadius = new(8);
        RowSpacing = 6;
        for (int i = 0; i < 6; i++)
            RowDefinitions.Add(new() { Height = i == 4 ? new(1, GridUnitType.Star) : GridLength.Auto });
        var title = Label("Interval details", 21);
        title.FontWeight = FontWeights.Bold;
        var close = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 12, Foreground = Bright },
            HorizontalAlignment = HorizontalAlignment.Right, Padding = new(8), MinWidth = 30
        };
        AutomationProperties.SetName(close, "Close interval details");
        ToolTipService.SetToolTip(close, "Close interval details");
        close.Click += (_, _) => Dismiss?.Invoke();
        Add(0, new Grid { Children = { title, close } });
        timestamp.Foreground = Muted;
        Add(1, timestamp);
        amount.FontWeight = FontWeights.Bold;
        Add(2, new Border
        {
            BorderBrush = Divider, BorderThickness = new(0, 1, 0, 1), Padding = new(0, 9, 0, 9), Child = amount
        });
        Add(3, Row("Project", null, true));
        scroll = new ScrollViewer
        {
            Content = records, MaxHeight = 340, VerticalAlignment = VerticalAlignment.Top,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Add(4, scroll);
        caption.TextWrapping = TextWrapping.Wrap;
        Add(5, new Border { BorderBrush = Divider, BorderThickness = new(0, 1, 0, 0), Padding = new(0, 7, 0, 0), Child = caption });
    }

    internal void Show(LocalTokenHistory history, DateTimeOffset start, TimeZoneInfo zone, bool excludeCache)
    {
        var from = TimeZoneInfo.ConvertTime(start, zone);
        var to = TimeZoneInfo.ConvertTime(start.AddMinutes(history.IntervalMinutes), zone);
        timestamp.Text = $"{from:dd MMM} · {from:HH:mm}–{to:HH:mm}";
        ToolTipService.SetToolTip(timestamp, $"{from:dd MMM yyyy HH:mm zzz} – {to:dd MMM yyyy HH:mm zzz}");
        int index = history.Intervals.Length - (int)((history.Through - start).Ticks / TimeSpan.FromMinutes(history.IntervalMinutes).Ticks);
        long? value = index >= 0 && index < history.Intervals.Length ? history.Intervals[index]?.Value(excludeCache) : null;
        amount.Text = value is long n ? $"{Analytics.Compact(n)} tokens" : "No recorded events";
        ToolTipService.SetToolTip(amount, value.HasValue ? $"{value:N0} tokens" : null);
        records.Children.Clear();
        foreach (var pair in history.ProjectsAt(start).OrderByDescending(x => x.Value.Value(excludeCache)).ThenBy(x => x.Key))
            records.Children.Add(Row(pair.Key, pair.Value, false));
        if (records.Children.Count == 0 && value.HasValue)
            records.Children.Add(Label("No project attribution available.", 13));
        scroll.ChangeView(null, 0, null, true);
        caption.Text = excludeCache
            ? "Cached input is shown separately and excluded from the total. Local counts are indicative."
            : "Local counts are indicative.";
    }

    private void Add(int row, FrameworkElement item)
    {
        SetRow(item, row);
        Children.Add(item);
    }

    private static Grid Row(string name, TokenInterval? tokens, bool header)
    {
        var row = new Grid
        {
            Padding = new(0, 6, 4, 6), BorderBrush = Divider, BorderThickness = new(0, 0, 0, 1), ColumnSpacing = 4
        };
        row.ColumnDefinitions.Add(new());
        for (int i = 0; i < 3; i++) row.ColumnDefinitions.Add(new() { Width = new(61) });
        var project = Label(name, 13);
        project.TextTrimming = TextTrimming.CharacterEllipsis;
        project.FontWeight = FontWeights.SemiBold;
        ToolTipService.SetToolTip(project, name);
        row.Children.Add(project);
        Field(1, "New", tokens?.NewInput);
        Field(2, "Cached", tokens?.Cached);
        Field(3, "Output", tokens?.Output);
        return row;

        void Field(int col, string key, long? value)
        {
            var item = Label(header ? key : Analytics.Compact(value.GetValueOrDefault()), 13, mono: !header);
            item.TextAlignment = TextAlignment.Right;
            item.FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal;
            if (!header)
            {
                string description = $"{name} · {key} · {value:N0} tokens";
                ToolTipService.SetToolTip(item, description);
                AutomationProperties.SetName(item, description);
            }
            SetColumn(item, col);
            row.Children.Add(item);
        }
    }

    private static TextBlock Label(string text, double size, bool mono = false)
    {
        var item = new TextBlock { Text = text, FontSize = size, Foreground = Bright, VerticalAlignment = VerticalAlignment.Center };
        if (mono) item.FontFamily = new("Cascadia Mono, Consolas");
        return item;
    }

    private static SolidColorBrush Green(byte r, byte g, byte b) => new(ColorHelper.FromArgb(255, r, g, b));
}
