using Microsoft.UI.Xaml.Media;
using System.Globalization;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private static readonly SolidColorBrush ForecastAmber = new(Rgb(0xFFC233));
    private static readonly SolidColorBrush QuotaRed = new(Rgb(0xF83C24));
    private static readonly SolidColorBrush QuotaGreen = new(Rgb(0x36CD73));
    private bool IsCompact => settings.CompactMode;
    private readonly FlipTile fiveHour = new("Five-hour quota left", 128, 20, SecondaryText, showAccent: true, sizingCharacters: 5);
    private readonly FlipTile fiveReset = new("Five-hour reset in", 125, 20, SecondaryText, sizingCharacters: 7);
    private readonly FlipTile weekly = new("Weekly quota left", 128, 20, SecondaryText, showAccent: true, sizingCharacters: 5);
    private readonly FlipTile weeklyReset = new("Weekly reset in", 125, 20, SecondaryText, sizingCharacters: 7);
    private readonly WeeklyResetDateTile weeklyResetDate = new(SecondaryText);
    private readonly FlipTile forecastMessage = new("Quota forecast", 324, 20, SecondaryText, sizingCharacters: 17);
    private long? forecastResetAt;
    private long forecastStarted;

    private void SetCompactMode(bool compact)
    {
        if (compact == IsCompact) return;
        if (!IsDocked && compact)
        {
            var size = AppWindow.ClientSize;
            expandedSize = new(size.Width, Math.Max(1, size.Height - costExpansionPixels));
        }
        RequestWidgetFit(compact || IsDocked ? null : expandedSize);
        if (!compact) expandedSize = null;
        UpdateSettings(next => next.CompactMode = compact);
    }

    private static Brush? ProgressColor(double? percent) => percent switch
    {
        null => null,
        <= 20 => QuotaRed,
        <= 50 => ForecastAmber,
        _ => QuotaGreen
    };

    private void UpdateDetails(long now)
    {
        bool animate = CanAnimateWidget;
        PresentAllowance(state.FiveHourAllowance, fiveHour, fiveReset, now, animate, "5-hour");
        PresentAllowance(state.WeeklyAllowance, weekly, weeklyReset, now, animate, "weekly");
        weeklyResetDate.Set(state.WeeklyAllowance, now, animate, settings.TimeZoneId);

        bool waiting = state.ResetsAt <= now;
        bool estimate = !waiting && state.ForecastAvailable && state.Remaining > 0;
        bool warning = !waiting && state.ResetForecast?.Warning == true;
        string? period = SelectedQuotaName;
        string caption = $"{period ?? "Quota"} forecast";
        string message = state.Remaining switch
        {
            null => "NO QUOTA DATA",
            _ when waiting => "UPDATING QUOTA",
            <= 0 => "QUOTA USED UP",
            _ when state.ResetsAt is null => "NO RESET TIME",
            _ when !estimate => state.ResetForecast?.Message == "NO OBSERVED CONSUMPTION"
                ? "NO USAGE YET" : "GATHERING DATA",
            _ when warning => "MAY RUN OUT EARLY",
            _ => "LASTS UNTIL RESET"
        };
        string detail = waiting ? "Waiting for the new quota." : state.ForecastDetail;
        long? upcoming = !waiting && state.Remaining.HasValue ? state.ResetsAt : null;
        if (forecastResetAt != upcoming)
        {
            forecastResetAt = upcoming;
            forecastStarted = now;
        }
        // The header identifies the field. All changing values share the same 17 flaps.
        List<string> pages = [message];
        if (period == "Weekly" && upcoming.HasValue && state.ResetCalendarDate is { Length: > 0 } calendar
            && state.SelectedResetCompact is { Length: >= 5 } compact)
        {
            string date = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(calendar.ToLowerInvariant());
            string time = compact[^5..];
            string reset = $"Weekly reset · {date} · {time}";
            detail = $"{reset} ({settings.TimeZoneId})\n{detail}";
            int separator = calendar.IndexOf(' ');
            if (separator > 0)
            {
                pages.Add($"RESET · {calendar[..separator]}");
                pages.Add(calendar[(separator + 1)..]);
                pages.Add($"RESET AT {time}");
            }
        }
        if (estimate && upcoming.HasValue)
        {
            pages.Add($"{state.ForecastCompact.ToUpperInvariant()} LEFT");
            detail = $"Estimated time left: {state.ForecastCompact}\n{detail}";
        }
        int page = reordering ? 0 : (int)(Math.Max(0, now - forecastStarted) / 5 % pages.Count);
        forecastMessage.SetCaption(caption);
        forecastMessage.SetInk(warning ? ForecastAmber : null);
        forecastMessage.Set(pages[page], animate);
        DescribeMetric(forecastMessage, detail);
    }

    private void PresentAllowance(AllowanceDisplay? allowance, FlipTile percent, FlipTile reset, long now,
                                  bool animate, string quota)
    {
        percent.Set(allowance is null ? "—" : FormattableString.Invariant($"{allowance.Remaining:0.#}%"), animate);
        percent.SetProgress(allowance?.Remaining, ProgressColor(allowance?.Remaining));
        reset.Set(allowance?.ResetsAt is { } end ? FormatResetDuration(end - now) : "—", animate);
        DescribeMetric(reset, allowance?.ResetCompact is { } timestamp
            ? $"The {quota} quota resets on {timestamp} ({settings.TimeZoneId})."
            : $"Reset time for the {quota} quota is unavailable.");
        DescribeMetric(percent, $"Percentage left in the {quota} quota.");
    }

    private static string FormatResetDuration(long seconds)
    {
        long minutes = (Math.Max(0, seconds) + 59) / 60, hours = minutes / 60;
        return hours >= 24
            ? FormattableString.Invariant($"{hours / 24:00}d {hours % 24:00}h")
            : FormattableString.Invariant($"{hours:00}h {minutes % 60:00}m");
    }
}
