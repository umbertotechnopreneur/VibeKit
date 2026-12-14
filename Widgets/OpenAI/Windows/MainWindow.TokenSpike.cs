using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private TokenSpikeToast? tokenSpikeToast;
    private DateTimeOffset lastSpikeIntervalUsed = DateTimeOffset.UtcNow;

    private bool TokenSpikeAlertsActive(DateTimeOffset now) =>
        settings.TokenSpikeAlerts && now >= settings.TokenSpikeMutedUntilUtc.GetValueOrDefault();

    private void ApplyTokenHistorySettings(WidgetSettings previous)
    {
        bool samplingChanged = previous.TimeZoneId != settings.TimeZoneId ||
            previous.TokenSampleMinutes != settings.TokenSampleMinutes;
        bool alertsChanged = previous.TokenSpikeAlerts != settings.TokenSpikeAlerts ||
            previous.TokenSpikeMutedUntilUtc != settings.TokenSpikeMutedUntilUtc;
        if (!samplingChanged && !alertsChanged) return;

        lastSpikeIntervalUsed = DateTimeOffset.UtcNow;
        CloseTokenSpikeToast();
        if (samplingChanged)
        {
            if (previous.TimeZoneId != settings.TimeZoneId) lastLocalArchiveDay = null;
            ResetLocalReader();
            RefreshUsageWindows();
        }
        else
        {
            StopUnusedReader();
        }

        UpdateLocalHistory();
    }

    private void EvaluateTokenSpike(LocalTokenHistory snapshot)
    {
        var now = DateTimeOffset.UtcNow;
        if (closed || exitPending || !TokenSpikeAlertsActive(now) || snapshot.Partial ||
            snapshot.Through <= settings.TokenSpikeMutedUntilUtc.GetValueOrDefault() ||
            snapshot.Through <= lastSpikeIntervalUsed ||
            now - snapshot.Through >= TimeSpan.FromMinutes(snapshot.IntervalMinutes))
            return;

        lastSpikeIntervalUsed = snapshot.Through;
        if (tokenSpikeToast is not null || !TokenSpike.TryDetect(snapshot, out var spike)) return;

        // The popup has a custom surface, so ask the shell if it can interrupt the user.
        const int acceptsNotifications = 5;
        if (SHQueryUserNotificationState(out int state) != 0 || state != acceptsNotifications) return;

        try
        {
            var toast = new TokenSpikeToast(spike, () => OpenTokenHistory(spike),
                () => UpdateSettings(next => next.TokenSpikeMutedUntilUtc = DateTimeOffset.UtcNow.AddHours(1)));
            tokenSpikeToast = toast;
            toast.Closed += (_, _) =>
            {
                if (ReferenceEquals(tokenSpikeToast, toast)) tokenSpikeToast = null;
            };
            var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
            toast.ShowInWorkArea(display.WorkArea, root.XamlRoot?.RasterizationScale ?? 1);
            PlayAlertDing();
        }
        catch (Exception error)
        {
            CloseTokenSpikeToast();
            Diagnostics.Record("tokens.alert.failed", error.GetType().Name);
        }
    }

    private void CloseTokenSpikeToast() => tokenSpikeToast?.Close();

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHQueryUserNotificationState(out int state);
}

internal readonly record struct TokenSpike(DateTimeOffset Start, int Minutes, long Tokens, double Ratio)
{
    private const int MinimumPreviousSamples = 6;
    private const double MinimumRatio = 3;

    internal static bool TryDetect(LocalTokenHistory snapshot, out TokenSpike spike)
    {
        spike = default;
        var values = snapshot.Intervals.AsSpan();
        if (values.Length <= MinimumPreviousSamples || values[^1] is not { Total: > 0 } current) return false;

        // Ignore gaps. The median of prior active periods resists isolated bursts.
        var previous = new List<long>(values.Length - 1);
        foreach (var interval in values[..^1])
        {
            if (interval is { Total: > 0 } sample) previous.Add(sample.Total);
        }
        if (previous.Count < MinimumPreviousSamples) return false;

        previous.Sort();
        int middle = previous.Count / 2;
        double typical = previous.Count % 2 == 0
            ? (previous[middle - 1] + (double)previous[middle]) / 2
            : previous[middle];
        double ratio = current.Total / typical;
        if (ratio < MinimumRatio) return false;

        int minutes = snapshot.IntervalMinutes;
        spike = new(snapshot.Through.AddMinutes(-minutes), minutes, current.Total, ratio);
        return true;
    }
}
