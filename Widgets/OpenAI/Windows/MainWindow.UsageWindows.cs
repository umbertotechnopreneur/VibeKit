using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private readonly LocalTokenReader tokenReader;
    private TokenHistoryWindow? recorder;
    private CounterDetailsWindow? counterDetails;
    private LocalTokenHistory? localTokens;
    private CancellationTokenSource? localRead;
    private DateTimeOffset nextLocalRead;
    private DateOnly? lastLocalArchiveDay;
    private string localNotice = "";
    private int historyHours = 6;
    private bool historyExcludeCache;

    private void ShowTokenHistory() => OpenTokenHistory();

    private void OpenTokenHistory(TokenSpike? spike = null)
    {
        if (closed || exitPending) return;
        if (recorder is null)
        {
            recorder = new TokenHistoryWindow(ShowCounterDetails, historyHours, historyExcludeCache, (hours, excludeCache) =>
            {
                historyHours = hours;
                historyExcludeCache = excludeCache;
                if (RequestedTokenDays > (localTokens?.Days.Length ?? 0))
                {
                    nextLocalRead = default;
                    UpdateLocalHistory();
                }
                RefreshUsageWindows();
            });
            recorder.Closed += (_, _) =>
            {
                recorder = null;
                StopUnusedReader();
                RefreshUsageWindows();
            };
            PrepareUsageWindow(recorder, 1120, 640);
        }
        if (spike is { } alert) recorder.ShowInterval(alert.Start, alert.Minutes);
        BringForward(recorder);
        UpdateLocalHistory();
        RefreshUsageWindows();
    }

    private void ShowCounterDetails()
    {
        if (closed || exitPending) return;
        if (counterDetails is null)
        {
            counterDetails = new CounterDetailsWindow();
            counterDetails.Closed += (_, _) => { counterDetails = null; StopUnusedReader(); };
            PrepareUsageWindow(counterDetails, 920, 654);
        }
        BringForward(counterDetails);
        UpdateLocalHistory();
        RefreshUsageWindows();
    }

    private void PrepareUsageWindow(Window window, int width, int height)
    {
        SetOwnerFor(window);
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Branding", "app-icon.ico"));
        Window anchor = window == counterDetails && recorder is not null ? recorder : this;
        var area = DisplayArea.GetFromWindowId(anchor.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        double scale = anchor.Content?.XamlRoot?.RasterizationScale ?? 1;
        int w = (int)Math.Min(width * scale, area.Width * .94);
        int h = (int)Math.Min(height * scale, area.Height * .94);
        window.AppWindow.MoveAndResize(new(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
    }

    private void BringForward(Window window)
    {
        SyncOwnedWindowZOrder(window);
        if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        window.Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
    }

    private TimeZoneInfo ReportingZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZoneId); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        { return TimeZoneInfo.Local; }
    }

    private void RefreshUsageWindows()
    {
        if (closed || (recorder is null && counterDetails is null)) return;
        var zone = ReportingZone();
        recorder?.Present(localTokens, zone, localNotice, settings.TokenSampleMinutes);
        counterDetails?.Present(localTokens, historyHours, zone, localNotice, historyExcludeCache, settings.TokenSampleMinutes);
    }

    private int RequestedTokenDays => (recorder is not null || counterDetails is not null) && historyHours > 24 ? 30 : 0;

    // The existing UI clock only schedules local work. This never starts a Codex process.
    private async void UpdateLocalHistory()
    {
        var now = DateTimeOffset.UtcNow;
        if (closed || exitPending || localRead is not null) return;
        if (recorder is null && counterDetails is null && !TokenSpikeAlertsActive(now)) return;
        if (now < nextLocalRead) return;
        int minutes = settings.TokenSampleMinutes;
        var zone = ReportingZone();
        var end = LocalTokenHistory.Boundary(now.AddSeconds(-2), zone, minutes);
        var archiveDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(end, zone).DateTime);
        int days = RequestedTokenDays;
        // Keep yesterday's aggregate even if only the short chart or alerts are in use.
        if (days == 0 && archiveDay != lastLocalArchiveDay) days = 2;
        nextLocalRead = end.AddMinutes(minutes).AddSeconds(2);
        using var cancel = new CancellationTokenSource();
        localRead = cancel;
        localNotice = "Reading local token counters…";
        RefreshUsageWindows();
        try
        {
            var snapshot = await Task.Run(() => tokenReader.Read(end, cancel.Token, minutes, zone, days), cancel.Token);
            if (cancel.IsCancellationRequested) return;
            if (days > 0) lastLocalArchiveDay = archiveDay;
            localTokens = snapshot;
            localNotice = snapshot.Partial ? "Partial history · Some records could not be read."
                : snapshot.ArchiveUnavailable ? "Local daily archive unavailable." : "";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
        catch (Exception e)
        {
            if (cancel.IsCancellationRequested) return;
            localTokens = null;
            localNotice = "Local history unavailable. Check access to the Codex session folder.";
            Diagnostics.Record("tokens.local.failed", e.GetType().Name);
        }
        finally
        {
            if (ReferenceEquals(localRead, cancel)) localRead = null;
        }
        RefreshUsageWindows();
        if (localTokens is { } latest) EvaluateTokenSpike(latest);
    }

    private void StopUnusedReader()
    {
        if (!closed && (recorder is not null || counterDetails is not null || TokenSpikeAlertsActive(DateTimeOffset.UtcNow))) return;
        ResetLocalReader();
    }

    private void ResetLocalReader()
    {
        localRead?.Cancel();
        localRead = null;
        nextLocalRead = default;
        localTokens = null;
        localNotice = "";
    }

    private void CloseUsageWindows()
    {
        CloseTokenSpikeToast();
        recorder?.Close();
        counterDetails?.Close();
        StopUnusedReader();
    }

    internal static HyperlinkButton OfficialUsageLink()
    {
        var link = new HyperlinkButton { Content = "View official usage on OpenAI ↗", Padding = new(4) };
        AutomationProperties.SetName(link, "View official usage on OpenAI in your browser");
        ToolTipService.SetToolTip(link, CodexUsageUrl);
        link.Click += (_, _) => OpenLink(CodexUsageUrl);
        return link;
    }
}
