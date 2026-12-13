using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenAIUsage.Windows;

internal sealed class WeeklyResetDateTile : Grid, IWidgetTile
{
    internal const string FieldKey = "weekly-reset-date";
    internal const string FieldLabel = "Weekly reset date";
    private const double Gap = 4;
    private readonly TextBlock caption;
    private readonly FlipTile date;
    private readonly FlipTile time;
    private readonly Grid face = new() { ColumnSpacing = Gap };

    public WeeklyResetDateTile(Brush captionBrush)
    {
        VerticalAlignment = VerticalAlignment.Center;
        RowDefinitions.Add(new());
        RowDefinitions.Add(new());
        caption = FlipTile.CreateCaption(FieldLabel, captionBrush);
        // Reserve the longest English weekday and month so the clock stays put.
        date = new(FieldLabel, 0, 20, captionBrush, sizingCharacters: "WEDNESDAY 30 SEPTEMBER 2026".Length);
        time = new("Reset time", 0, 20, captionBrush, sizingCharacters: 5, fixedColumns: true);
        time.SetInk(new SolidColorBrush(Colors.Gold));
        foreach (var part in new[] { date, time })
        {
            part.SetLabelPosition("hidden");
            AutomationProperties.SetAccessibilityView(part, AccessibilityView.Raw);
            face.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            SetColumn(part, face.Children.Count);
            face.Children.Add(part);
        }
        Children.Add(caption);
        Children.Add(face);
        AutomationProperties.SetAutomationId(this, "WeeklyResetDate");
        FitWidth(PreferredWidth, 20);
        SetLabelPosition("above");
    }

    TextBlock IWidgetTile.Caption => caption;
    public double MinimumTileWidth => 120;
    public double PreferredWidth => date.PreferredWidth + Gap + time.PreferredWidth;
    public bool CanExpand => true;

    private double TimeWidth(double width) => Math.Clamp(
        Math.Round((width - Gap) * time.PreferredWidth / (PreferredWidth - Gap)), 60, time.PreferredWidth);

    // A narrow date can shrink locally without making every other field tiny.
    public double FontLimit(double available) =>
        Math.Max(14, date.FontLimit(available - Gap - TimeWidth(available)));

    public void FitWidth(double available, double fontSize)
    {
        double width = Math.Max(MinimumTileWidth, available);
        if (Width != width) Width = width;
        double timeWidth = TimeWidth(width);
        date.FitWidth(width - Gap - timeWidth, fontSize);
        time.FitWidth(timeWidth, fontSize);
    }

    public void SetLabelPosition(string position) => FlipTile.PlaceCaption(this, caption, face, position);

    public void Set(AllowanceDisplay? weekly, long now, bool animate, string timeZone)
    {
        bool upcoming = weekly?.ResetsAt > now;
        string day = upcoming ? weekly?.ResetCalendarDate ?? "—" : "—";
        string clock = upcoming ? weekly?.ResetTime ?? "—" : "—";
        date.Set(day, animate);
        time.Set(clock, animate);
        string detail = upcoming ? $"{FieldLabel}: {day} · {clock} ({timeZone})"
            : weekly?.ResetsAt is null ? "Weekly reset date unavailable." : "Waiting for the next weekly reset.";
        if (ToolTipService.GetToolTip(this) as string == detail) return;
        ToolTipService.SetToolTip(this, detail);
        AutomationProperties.SetName(this, detail);
    }
}
