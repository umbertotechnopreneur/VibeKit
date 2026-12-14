using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace OpenAIUsage.Windows;

internal sealed partial class CounterDetailsWindow : Window
{
    private const int DesignWidth = 900, DesignHeight = 600;
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    private static readonly SolidColorBrush Phosphor = Green(122, 255, 147);
    private static readonly SolidColorBrush Source = Green(103, 186, 121);
    private static readonly SolidColorBrush Rule = Green(47, 157, 87);
    private static readonly SolidColorBrush Screen = Green(2, 12, 5);
    private readonly TextBlock period = Text("", 29);
    private readonly TextBlock status = Text("", 15);
    private readonly TextBlock peakLabel;
    private readonly TextBlock peakSource = Text("Highest interval", 21, mono: true);
    private readonly TextBlock newInput = Value(), cached = Value(), output = Value();
    private readonly TextBlock total = Value(), withoutCache = Value(), peak = Value();

    internal CounterDetailsWindow()
    {
        Title = "OpenAI Usage · Token sources";
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
        }
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var bar = AppWindow.TitleBar;
            bar.BackgroundColor = bar.ButtonBackgroundColor = Screen.Color;
            bar.ForegroundColor = bar.ButtonForegroundColor = Phosphor.Color;
        }

        // Keep the footer and all six readings visible together on small work areas.
        var face = new Grid { Width = DesignWidth, Height = DesignHeight, Background = Screen };
        face.Children.Add(ScanLines());
        var screen = new Grid { Margin = new(23, 0, 23, 0) };
        face.Children.Add(screen);
        var top = Band(131, 1, .49);
        var heading = Text("Token sources", 53, bold: true);
        heading.FontWeight = FontWeights.Black;
        var titles = new StackPanel();
        titles.Children.Add(heading);
        var origin = Text("This PC  ·  Codex sessions  ·  token_count", 22);
        ToolTipService.SetToolTip(origin, "Saved and archived sessions in this local Codex profile. Counts may span accounts. Only recorded activity is included.");
        titles.Children.Add(origin);
        Cell(top, 0, titles);
        period.Margin = new(0, 0, 0, 27);
        Cell(top, 1, period, right: true);
        Add(top);
        Row("Counter", Text("Source", 24, bold: true), Text("Value", 24, bold: true), header: true);
        Row("New input", Field("Input minus cached"), newInput);
        Row("Cached input", Field("cached_input_tokens"), cached);
        Row("Output", Field("output_tokens"), output);
        Row("All tokens", Field("total_tokens"), total);
        Row("Excl. cache", Field("New input + output"), withoutCache);
        peakLabel = Row("Peak / 10 min", peakSource, peak);
        ToolTipService.SetToolTip(newInput, "Input processed without a cache hit. Cached input is already included in input tokens.");
        ToolTipService.SetToolTip(cached, "Input reused from cache. This is part of All tokens.");
        ToolTipService.SetToolTip(output, "Output reported by Codex. Reasoning tokens are already included.");
        ToolTipService.SetToolTip(total, "Sum of the increases in total_tokens for each local session during the selected period.");
        ToolTipService.SetToolTip(withoutCache, "All tokens minus cached_input_tokens for the selected period.");
        ToolTipService.SetToolTip(peak, "Largest recorded count for one interval, using the filter from Token history.");

        status.Margin = new(5, 0, 5, 0);
        status.Height = 32;
        status.LineHeight = 32;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        Add(status);
        var footer = Band(79, 1, 1.42);
        footer.BorderBrush = Phosphor;
        footer.BorderThickness = new(0, 1, 0, 0);
        Cell(footer, 0, Text("All values are indicative.", 22));
        var official = MainWindow.OfficialUsageLink();
        var linkText = Text((string)official.Content, 24, bold: true);
        official.Content = new Border
        {
            Child = linkText, BorderBrush = Phosphor, BorderThickness = new(0, 0, 0, 2)
        };
        official.Foreground = Phosphor;
        Cell(footer, 1, official, right: true);
        Add(footer);
        Content = new Grid
        {
            RequestedTheme = ElementTheme.Dark, Background = Screen,
            Children = { new Viewbox { Child = face, Stretch = Stretch.Uniform } }
        };

        void Add(FrameworkElement band)
        {
            Grid.SetRow(band, screen.RowDefinitions.Count);
            screen.RowDefinitions.Add(new() { Height = GridLength.Auto });
            screen.Children.Add(band);
        }

        TextBlock Row(string name, TextBlock source, TextBlock value, bool header = false)
        {
            var row = Band(header ? 53 : 48, 31, 41, 28);
            row.BorderBrush = header ? Phosphor : Rule;
            row.BorderThickness = new(0, header ? 1 : 0, 0, 1);
            var label = Text(name, 24, bold: true);
            if (!header) Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(value, label);
            Cell(row, 0, label);
            Cell(row, 1, source);
            Cell(row, 2, value, right: true);
            Add(row);
            return label;
        }
    }

    internal void Present(LocalTokenHistory? history, int hours, TimeZoneInfo zone, string notice, bool excludeCache,
        int samplingMinutes = 10)
    {
        bool daily = hours > 24;
        int minutes = history?.IntervalMinutes ?? samplingMinutes;
        period.Text = daily ? $"Period {hours / 24} d" : $"Period {hours} h";
        peakLabel.Text = daily ? "Peak / day" : $"Peak / {minutes} min";
        peakSource.Text = excludeCache ? "Highest excl. cache" : daily ? "Highest day" : "Highest interval";
        TokenInterval? sum = null;
        long? high = null;
        string? bounds = null;
        if (history is not null)
        {
            try
            {
                if (daily)
                {
                    var days = history.Days.TakeLast(hours / 24).ToArray();
                    if (days.Length > 0)
                        bounds = $"{days[0].Day:dd MMM yyyy} – {days[^1].Day:dd MMM yyyy} · {zone.Id}";
                    foreach (var day in days) AddSample(day.Tokens);
                }
                else
                {
                    var end = TimeZoneInfo.ConvertTime(history.Through, zone);
                    var start = TimeZoneInfo.ConvertTime(history.Through.AddHours(-hours), zone);
                    bounds = $"{start:dd MMM HH:mm zzz} – {end:dd MMM HH:mm zzz}";
                    int count = Math.Min(history.Intervals.Length, hours * 60 / minutes);
                    foreach (var entry in history.Intervals.AsSpan(history.Intervals.Length - count))
                        AddSample(entry);
                }
            }
            catch (OverflowException)
            {
                sum = null;
                high = null;
                notice = "This period exceeds the supported token count.";
            }
            if (notice.Length == 0 && history.Partial) notice = "Some local records could not be read.";
            if (notice.Length == 0 && sum is null) notice = "No token events recorded for this period.";
        }
        ToolTipService.SetToolTip(period, bounds);
        status.Text = notice;
        ToolTipService.SetToolTip(status, notice.Length == 0 ? null : notice);
        newInput.Text = Number(sum?.NewInput);
        cached.Text = Number(sum?.Cached);
        output.Text = Number(sum?.Output);
        total.Text = Number(sum?.Total);
        withoutCache.Text = Number(sum?.Value(true));
        peak.Text = Number(high);

        void AddSample(TokenInterval? entry)
        {
            if (entry is not { } sample) return;
            sum = sum.GetValueOrDefault() + sample;
            high = Math.Max(high.GetValueOrDefault(), sample.Value(excludeCache));
        }
    }

    private static string Number(long? value) => value?.ToString("N0", CultureInfo.InvariantCulture) ?? "—";

    private static Grid Band(double height, params double[] widths)
    {
        var grid = new Grid { Height = height };
        foreach (double width in widths) grid.ColumnDefinitions.Add(new() { Width = new(width, GridUnitType.Star) });
        return grid;
    }

    private static void Cell(Grid row, int column, FrameworkElement content, bool right = false)
    {
        var cell = new Viewbox
        {
            Child = content, StretchDirection = StretchDirection.DownOnly, Margin = new(6, 2, 6, 2),
            HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(cell, column);
        row.Children.Add(cell);
    }

    private static TextBlock Field(string name) => Text(name, 21, mono: true);
    private static TextBlock Value() => Text("—", 25, mono: true, bold: true);

    private static TextBlock Text(string text, double size, bool mono = false, bool bold = false)
    {
        var label = new TextBlock
        {
            Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
            Foreground = mono && !bold ? Source : Phosphor,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal
        };
        if (mono) label.FontFamily = Mono;
        return label;
    }

    private static SolidColorBrush Green(byte red, byte green, byte blue) =>
        new(ColorHelper.FromArgb(255, red, green, blue));

    // A single one-pixel-wide texture avoids hundreds of separate visual elements.
    private static Image ScanLines()
    {
        var bitmap = new WriteableBitmap(1, DesignHeight);
        var pixels = new byte[DesignHeight * 4];
        for (int y = 0; y < DesignHeight; y += 3) pixels[y * 4 + 3] = 74;
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels);
        bitmap.Invalidate();
        return new Image { Source = bitmap, Stretch = Stretch.Fill, IsHitTestVisible = false };
    }
}
