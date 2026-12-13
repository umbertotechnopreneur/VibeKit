using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private readonly LocalTokenReader tokenReader = new();
    private TokenHistoryWindow? recorder;
    private CounterDetailsWindow? counterDetails;
    private LocalTokenHistory? localTokens;
    private CancellationTokenSource? localRead;
    private DateTimeOffset nextLocalRead;
    private string localNotice = "";
    private int historyHours = 6;
    private bool historyExcludeCache;

    private void ShowTokenHistory()
    {
        if (closed || exitPending) return;
        if (recorder is null)
        {
            recorder = new TokenHistoryWindow(ShowCounterDetails, historyHours, historyExcludeCache, (hours, excludeCache) =>
            {
                historyHours = hours;
                historyExcludeCache = excludeCache;
                RefreshUsageWindows();
            });
            recorder.Closed += (_, _) =>
            {
                recorder = null;
                StopUnusedReader();
                RefreshUsageWindows();
            };
            PositionUsageWindow(recorder, 950, 610);
        }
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
            PositionUsageWindow(counterDetails, 920, 654);
        }
        BringForward(counterDetails);
        UpdateLocalHistory();
        RefreshUsageWindows();
    }

    private void PositionUsageWindow(Window window, int width, int height)
    {
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Branding", "app-icon.ico"));
        Window anchor = window == counterDetails && recorder is not null ? recorder : this;
        var area = DisplayArea.GetFromWindowId(anchor.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        double scale = anchor.Content?.XamlRoot?.RasterizationScale ?? 1;
        int w = (int)Math.Min(width * scale, area.Width * .94);
        int h = (int)Math.Min(height * scale, area.Height * .94);
        window.AppWindow.MoveAndResize(new(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
    }

    private static void BringForward(Window window)
    {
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
        recorder?.Present(localTokens, zone, localNotice);
        counterDetails?.Present(localTokens, historyHours, zone, localNotice, historyExcludeCache);
    }

    // The existing UI clock only schedules local work. This never starts a Codex process.
    private async void UpdateLocalHistory()
    {
        if (closed || (recorder is null && counterDetails is null) || localRead is not null) return;
        var now = DateTimeOffset.UtcNow;
        if (now < nextLocalRead) return;
        var end = LocalTokenHistory.Boundary(now, ReportingZone());
        nextLocalRead = end.AddMinutes(LocalTokenHistory.Minutes).AddSeconds(2);
        using var cancel = new CancellationTokenSource();
        localRead = cancel;
        localNotice = "Reading local token counters…";
        try
        {
            var snapshot = await Task.Run(() => tokenReader.Read(end, cancel.Token), cancel.Token);
            if (cancel.IsCancellationRequested) return;
            localTokens = snapshot;
            localNotice = snapshot.Partial ? "Partial history · Some records could not be read." : "";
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
    }

    private void StopUnusedReader()
    {
        if (recorder is not null || counterDetails is not null) return;
        localRead?.Cancel();
        localRead = null;
        nextLocalRead = default;
        localTokens = null;
    }

    private void CloseUsageWindows()
    {
        recorder?.Close();
        counterDetails?.Close();
        StopUnusedReader();
    }

    internal static HyperlinkButton OfficialUsageLink()
    {
        const string url = "https://chatgpt.com/codex/settings/usage";
        var link = new HyperlinkButton { Content = "View official usage on OpenAI ↗", Padding = new(4) };
        AutomationProperties.SetName(link, "View official usage on OpenAI in your browser");
        ToolTipService.SetToolTip(link, url);
        link.Click += (_, _) => OpenLink(url);
        return link;
    }
}
