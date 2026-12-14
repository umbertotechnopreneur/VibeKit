using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using global::Windows.Foundation;
using global::Windows.System;
using InkPath = Microsoft.UI.Xaml.Shapes.Path;
using Color = global::Windows.UI.Color;

namespace OpenAIUsage.Windows;

/// <summary>Strip chart of completed intervals or calendar days. A missing interval breaks the trace.</summary>
internal sealed partial class TokenPaper : Grid
{
    private int minutes;
    private DateOnly[]? days;
    private readonly TextBlock speed = Print("", 12);
    private readonly Line horizontalGuide = Guide(), verticalGuide = Guide();
    private readonly Canvas plot = new()
    {
        Background = new SolidColorBrush(Colors.Transparent), IsTabStop = true, UseSystemFocusVisuals = true,
        MinHeight = 100, Margin = new(68, 13, 18, 32)
    };
    private readonly TextBlock heading = Print("", 12, true);
    private readonly TextBlock date = Print("", 12);
    private readonly TextBlock amount = Print("", 12, true);
    private readonly TextBlock range = Print("", 12);
    private readonly Polygon pen = new()
    {
        Width = 13, Height = 39, Stretch = Stretch.Fill,
        Points = new PointCollection
        {
            new(4, 0), new(9, 0), new(9, 5), new(13, 5), new(13, 24),
            new(9, 31), new(8, 38), new(6.5, 39), new(5, 38), new(4, 31), new(0, 24), new(0, 5), new(4, 5)
        },
        Stroke = Solid(0x392C20), StrokeThickness = .7, IsHitTestVisible = false,
        Fill = Shading(true, (0, 0x281E16), (.26, 0x7E6957), (.42, 0xFFF0C7),
            (.55, 0xBC9874), (.68, 0x594C43), (1, 0x221E1B))
    };
    private long?[] samples = [];
    private DateTimeOffset? end;
    private TimeZoneInfo reportingZone = TimeZoneInfo.Local;
    private double ceiling = 4;
    private int selected = -1;
    private int resting = -1;
    private DateTimeOffset? pinnedStart;

    internal event Action<string, long?>? Selected;
    internal event Action? PinChanged;
    internal DateTimeOffset? PinnedStart => pinnedStart;

    internal TokenPaper()
    {
        CornerRadius = new(5);
        Background = Shading(false, (0, 0x070604), (.1, 0x15110E), (.9, 0x15110E), (1, 0x080605));
        BorderBrush = Solid(0x61513D);
        BorderThickness = new(1);
        Padding = new(9, 7, 9, 8);
        RowDefinitions.Add(new() { Height = new(13) });
        RowDefinitions.Add(new());
        RowDefinitions.Add(new() { Height = new(13) });
        Add(this, Roller(), 0);
        Add(this, Roller(), 2);

        var sheet = new Grid
        {
            CornerRadius = new(2),
            Background = Shading(false, (0, 0x977B51), (.045, 0xEBD5A5), (.09, 0xF7E6BE),
                (.5, 0xF9E9C5), (.9, 0xF7E6BE), (.96, 0xEBD5A5), (1, 0x987C53))
        };
        for (int i = 0; i < 5; i++)
            sheet.RowDefinitions.Add(new() { Height = i == 2 ? new(1, GridUnitType.Star) : GridLength.Auto });
        Add(this, sheet, 1);
        Add(sheet, Perforations(), 0);
        Add(sheet, Perforations(), 4);

        var top = LineOfText();
        top.Margin = new(17, 2, 17, 0);
        var signal = new Polyline
        {
            Points = new PointCollection { new(0, 9), new(4, 9), new(4, 2), new(14, 2), new(14, 9), new(19, 9) },
            StrokeThickness = 1.6, Stroke = Solid(0x694125), VerticalAlignment = VerticalAlignment.Center
        };
        top.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { signal, heading } });
        SetColumn(speed, 1);
        top.Children.Add(speed);
        Add(sheet, top, 1);
        Add(sheet, plot, 2);
        var bottom = LineOfText();
        bottom.Margin = new(17, 0, 17, 2);
        bottom.BorderBrush = Solid(0xA5804B, 90);
        bottom.BorderThickness = new(0, 1, 0, 0);
        bottom.Padding = new(0, 7, 0, 0);
        var reading = new Grid { ColumnSpacing = 15 };
        reading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        reading.ColumnDefinitions.Add(new());
        reading.Children.Add(date);
        SetColumn(amount, 1);
        reading.Children.Add(amount);
        bottom.Children.Add(reading);
        SetColumn(range, 1);
        bottom.Children.Add(range);
        Add(sheet, bottom, 3);

        AutomationProperties.SetAutomationId(plot, "LocalTokenTrace");
        AutomationProperties.SetHelpText(plot, "Use the arrow keys to select a sample. Home and End select the first and last samples. Escape releases the pen.");
        plot.SizeChanged += (_, _) => Draw();
        plot.PointerMoved += (_, e) =>
        {
            var point = e.GetCurrentPoint(plot);
            SelectAt(point.Position.X, point.Properties.IsLeftButtonPressed);
        };
        plot.PointerPressed += (_, e) =>
        {
            plot.Focus(FocusState.Pointer);
            SelectAt(e.GetCurrentPoint(plot).Position.X, true);
        };
        plot.PointerExited += (_, _) => Select(resting);
        plot.PreviewKeyDown += (_, e) =>
        {
            if (samples.Length == 0) return;
            switch (e.Key)
            {
                case VirtualKey.Left: resting = Math.Max(0, selected - 1); break;
                case VirtualKey.Right: resting = Math.Min(samples.Length - 1, selected + 1); break;
                case VirtualKey.Home: resting = 0; break;
                case VirtualKey.End: resting = samples.Length - 1; break;
                case VirtualKey.Enter:
                case VirtualKey.Space: resting = selected; break;
                case VirtualKey.Escape: ClearPin(); e.Handled = true; return;
                default: return;
            }
            e.Handled = true;
            Pin(resting);
            Select(resting);
        };
    }

    internal void Set(long?[] values, DateTimeOffset? through, TimeZoneInfo zone, bool excludeCache,
        int intervalMinutes, DateOnly[]? calendarDays, DateTimeOffset? requestedStart)
    {
        if (calendarDays is not null || minutes != intervalMinutes) pinnedStart = null;
        if (requestedStart is not null) pinnedStart = requestedStart;
        days = calendarDays;
        minutes = intervalMinutes;
        samples = values;
        reportingZone = zone;
        end = through;
        // Keep a pinned observation at its timestamp when the paper advances. Otherwise,
        // rest on the newest recorded sample, even after a period of inactivity.
        resting = Array.FindLastIndex(values, v => v.HasValue);
        if (resting < 0) resting = values.Length - 1;
        if (through is null) pinnedStart = null;
        if (pinnedStart is { } pinned && through is { } until)
        {
            var elapsed = until - pinned;
            long bucket = TimeSpan.FromMinutes(minutes).Ticks;
            if (elapsed.Ticks > 0 && elapsed.Ticks % bucket == 0 && elapsed.Ticks / bucket <= values.Length)
                resting = values.Length - (int)(elapsed.Ticks / bucket);
            else pinnedStart = null;
        }
        heading.Text = excludeCache ? "STRIP RECORDER / EXCL. CACHE" : "STRIP RECORDER / ALL TOKENS";
        speed.Text = days is null ? $"{minutes} MIN / SAMPLE" : "1 DAY / SAMPLE";
        ceiling = ScaleLimit(samples.Length == 0 ? 0 : samples.Max() ?? 0);
        range.Text = $"Range   0 – {Analytics.Compact(ceiling)}";
        selected = -1;
        Select(resting);
        Draw();
    }

    private static double ScaleLimit(long peak)
    {
        // Four major labelled divisions, with enough headroom for the pen at the top.
        double step = Math.Max(1, peak * 1.025 / 4);
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(step)));
        double unit = step / magnitude;
        return 4 * magnitude * (unit <= 1 ? 1 : unit <= 2 ? 2 : unit <= 2.5 && magnitude >= 10 ? 2.5 :
            unit <= 3 ? 3 : unit <= 4 ? 4 : unit <= 5 ? 5 : unit <= 8 ? 8 : 10);
    }

    private DateTimeOffset LocalTime(int boundary) => end is { } through
        ? TimeZoneInfo.ConvertTime(through.AddMinutes((boundary - samples.Length) * minutes), reportingZone)
        : default;

    private Point Position(int i) => new(
        plot.ActualWidth * (i + .5) / samples.Length,
        plot.ActualHeight * (1 - samples[i].GetValueOrDefault() / ceiling));

    private void SelectAt(double x, bool pin)
    {
        if (samples.Length == 0 || plot.ActualWidth <= 0 || (!pin && pinnedStart.HasValue)) return;
        int i = Math.Clamp((int)(samples.Length * x / plot.ActualWidth), 0, samples.Length - 1);
        if (pin) Pin(i);
        Select(i);
    }

    private void Pin(int index)
    {
        resting = index;
        if (days is not null || end is null) return;
        var stamp = end.Value.AddMinutes((index - samples.Length) * minutes);
        if (pinnedStart == stamp) return;
        pinnedStart = stamp;
        MovePen();
        PinChanged?.Invoke();
    }

    internal void ClearPin()
    {
        pinnedStart = null;
        resting = Array.FindLastIndex(samples, sample => sample.HasValue);
        if (resting < 0) resting = samples.Length - 1;
        Select(resting);
        MovePen();
        PinChanged?.Invoke();
    }

    private void Select(int index)
    {
        if (index == selected || index < 0 || index >= samples.Length) return;
        selected = index;
        var value = samples[index];
        var start = LocalTime(index);
        string label = end.HasValue ? $"{start:HH:mm}–{LocalTime(index + 1):HH:mm}" : $"{minutes} min";
        date.Text = days is not null ? days[index].ToString("dd MMM yyyy") : end.HasValue ? $"{start:dd MMM} · {label}" : "";
        amount.Text = value is long count ? $"{count:N0} tokens" : end.HasValue ? "No recorded events" : "No data";
        AutomationProperties.SetName(plot, $"{heading.Text}, {date.Text}, {amount.Text}");
        if (days is null) Selected?.Invoke(label, value);
        MovePen();
    }

    private void MovePen()
    {
        horizontalGuide.Visibility = verticalGuide.Visibility = Visibility.Collapsed;
        if (selected < 0 || samples[selected] is null)
        {
            pen.Visibility = Visibility.Collapsed;
            return;
        }
        Point point = Position(selected);
        pen.Visibility = Visibility.Visible;
        pen.Height = Math.Min(39, point.Y + 12);
        Canvas.SetLeft(pen, point.X - pen.Width / 2);
        Canvas.SetTop(pen, point.Y - pen.Height);
        if (pinnedStart is null) return;
        horizontalGuide.Y1 = horizontalGuide.Y2 = point.Y;
        horizontalGuide.X2 = point.X;
        verticalGuide.X1 = verticalGuide.X2 = point.X;
        verticalGuide.Y1 = point.Y;
        verticalGuide.Y2 = plot.ActualHeight;
        horizontalGuide.Visibility = verticalGuide.Visibility = Visibility.Visible;
    }

    private static Line Guide() => new()
    {
        IsHitTestVisible = false, Stroke = Solid(0x342111), StrokeThickness = 1.1,
        StrokeDashArray = new DoubleCollection { 3, 3 }
    };

    private void Draw()
    {
        double w = plot.ActualWidth, h = plot.ActualHeight;
        if (w <= 0 || h <= 0 || samples.Length == 0) return;
        plot.Children.Clear();
        // Draw two grid geometries instead of hundreds of XAML line controls.
        var fine = new GeometryGroup();
        var heavy = new GeometryGroup();
        int columns = days is not null ? samples.Length : samples.Length <= 12 ? 12 : 36;
        int subdivisions = Math.Clamp((int)(w / columns / 3.5), 2, 5);
        for (int i = 1; i < columns * subdivisions; i++)
        {
            double x = i * w / (columns * subdivisions);
            (i % subdivisions == 0 ? heavy : fine).Children.Add(Segment(x, 0, x, h));
        }
        int rows = Math.Clamp((int)(h / 8 / 3.5), 2, 5);
        for (int i = 1; i < 8 * rows; i++)
        {
            double y = i * h / (8 * rows);
            (i % rows == 0 ? heavy : fine).Children.Add(Segment(0, y, w, y));
        }
        Stroke(fine, Solid(0xAA6D27, 56), .8);
        Stroke(heavy, Solid(0xA46824, 106), 1);
        Stroke(new RectangleGeometry { Rect = new Rect(0, 0, w, h) }, Solid(0x634121), 1.7);
        for (int i = 0; i <= 4; i++)
            Axis(Analytics.Compact(ceiling * (4 - i) / 4), -65, h * i / 4 - 9, TextAlignment.Right, 59);
        if (days is not null)
        {
            DrawDays(days, w, h);
            plot.Children.Add(pen);
            MovePen();
            return;
        }
        if (end.HasValue)
        {
            int ticks = w < 480 ? 3 : 6;
            for (int i = 0; i <= ticks; i++)
            {
                var instant = end.Value.AddMinutes((i - ticks) * samples.Length * minutes / (double)ticks);
                string time = TimeZoneInfo.ConvertTime(instant, reportingZone).ToString("HH:mm");
                double x = Math.Clamp(i * w / ticks - 25, 0, Math.Max(0, w - 50));
                Axis(time, x, h + 5, i == 0 ? TextAlignment.Left : i == ticks ? TextAlignment.Right : TextAlignment.Center, 50);
            }
        }

        var trace = new GeometryGroup();
        for (int i = 0; i < samples.Length; i++)
        {
            if (samples[i] is null) continue;
            var p = Position(i);
            if (i > 0 && samples[i - 1].HasValue)
                trace.Children.Add(new LineGeometry { StartPoint = Position(i - 1), EndPoint = p });
            else if (i == samples.Length - 1 || samples[i + 1] is null)
                trace.Children.Add(Segment(p.X - 1, p.Y, p.X + 1, p.Y));
        }
        Stroke(trace, Solid(0x49301F), 1.95);
        plot.Children.Add(horizontalGuide);
        plot.Children.Add(verticalGuide);
        plot.Children.Add(pen);
        MovePen();
    }

    private void DrawDays(DateOnly[] dates, double width, double height)
    {
        double step = width / dates.Length;
        double bar = Math.Min(52, step * .6);
        var gaps = new GeometryGroup();
        var bars = new GeometryGroup();
        for (int i = 0; i < dates.Length; i++)
        {
            var point = Position(i);
            if (samples[i].HasValue)
            {
                // A recorded zero leaves a baseline mark. Unknown days are hatched.
                double top = Math.Min(point.Y, height - 2);
                bars.Children.Add(new RectangleGeometry { Rect = new(point.X - bar / 2, top, bar, height - top) });
                continue;
            }
            int first = i;
            while (i + 1 < dates.Length && samples[i + 1] is null) i++;
            double left = first * step, right = (i + 1) * step;
            for (double x = left - height; x < right; x += 8)
            {
                double a = Math.Max(left, x), b = Math.Min(right, x + height);
                gaps.Children.Add(Segment(a, height - (a - x), b, height - (b - x)));
            }
            if (right - left > 110)
                Axis("No local data", left, height / 2 - 9, TextAlignment.Center, right - left);
        }
        Stroke(gaps, Solid(0x8C6234, 88), .8);
        plot.Children.Add(new InkPath { Data = bars, Fill = Solid(0x49301F), IsHitTestVisible = false });
        int skip = dates.Length == 7 ? (width < 470 ? 2 : 1) : 7;
        for (int i = 0; i < dates.Length; i++)
        {
            if (i != dates.Length - 1 && (i % skip != 0 || (dates.Length - 1 - i) * step < 62)) continue;
            double x = Math.Clamp((i + .5) * step - 30, 0, Math.Max(0, width - 60));
            Axis(dates[i].ToString("dd MMM"), x, height + 5, TextAlignment.Center, 60);
        }
    }

    private void Axis(string text, double x, double y, TextAlignment alignment, double width)
    {
        var label = Print(text, 11.5);
        label.TextAlignment = alignment;
        label.IsHitTestVisible = false;
        label.Width = width;
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        plot.Children.Add(label);
    }

    private void Stroke(Geometry geometry, Brush color, double thickness) =>
        plot.Children.Add(new InkPath
        {
            Data = geometry, Stroke = color, StrokeThickness = thickness, IsHitTestVisible = false,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        });

    private static LineGeometry Segment(double x, double y, double x2, double y2) =>
        new() { StartPoint = new(x, y), EndPoint = new(x2, y2) };

    private static Border Roller() => new()
    {
        CornerRadius = new(3), Margin = new(4, 0, 4, 0),
        Background = Shading(false, (0, 0x14110F), (.18, 0x6C6359), (.33, 0xC6C0B1),
            (.46, 0x999382), (.75, 0x454037), (1, 0x171411))
    };

    private static Canvas Perforations()
    {
        var rail = new Canvas { Height = 20, IsHitTestVisible = false };
        var holes = new InkPath { Fill = Solid(0x271B0F), Stroke = Solid(0xFFEBBF, 144), StrokeThickness = .65 };
        rail.Children.Add(holes);
        rail.SizeChanged += (_, e) =>
        {
            double width = e.NewSize.Width;
            int count = Math.Max(1, (int)(width / 20));
            var dots = new GeometryGroup();
            for (int i = 0; i < count; i++)
                dots.Children.Add(new EllipseGeometry { Center = new((i + .5) * width / count, 10), RadiusX = 3.6, RadiusY = 3.6 });
            holes.Data = dots;
        };
        return rail;
    }

    private static Grid LineOfText()
    {
        var line = new Grid { ColumnSpacing = 8 };
        line.ColumnDefinitions.Add(new());
        line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        return line;
    }

    private static void Add(Grid parent, FrameworkElement element, int row)
    {
        SetRow(element, row);
        parent.Children.Add(element);
    }

    private static TextBlock Print(string text, double size, bool strong = false) => new()
    {
        Text = text, FontSize = size, FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        Foreground = Solid(strong ? 0x4A301Cu : 0x653817u), TextWrapping = TextWrapping.Wrap,
        FontWeight = strong ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal
    };

    private static Color Tint(uint rgb, byte alpha = 255) =>
        ColorHelper.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static SolidColorBrush Solid(uint rgb, byte alpha = 255) => new(Tint(rgb, alpha));

    internal static LinearGradientBrush Shading(bool horizontal, params (double Offset, uint Color)[] stops)
    {
        var gradient = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = horizontal ? new(1, 0) : new(0, 1) };
        foreach (var stop in stops)
            gradient.GradientStops.Add(new() { Offset = stop.Offset, Color = Tint(stop.Color) });
        return gradient;
    }
}
