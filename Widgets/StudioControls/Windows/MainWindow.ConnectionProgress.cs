using System.Diagnostics;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(12);

    private async Task ShowConnectionAttemptAsync(Func<CancellationToken, Task> attempt, TimeSpan? timeout = null, bool manual = false)
    {
        TimeSpan limit = timeout ?? ConnectionTimeout;
        using var cancelled = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(limit);
        using var attemptToken = CancellationTokenSource.CreateLinkedTokenSource(cancelled.Token, deadline.Token, lifetime.Token);
        var clock = Stopwatch.StartNew();
        var progress = new ProgressBar { Maximum = limit.TotalSeconds, Value = limit.TotalSeconds };
        var countdown = Text("");
        var outcome = Text("");
        AutomationProperties.SetLiveSetting(outcome, AutomationLiveSetting.Polite);
        var content = Column(10);
        content.Children.Add(countdown);
        content.Children.Add(progress);
        content.Children.Add(outcome);
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot, RequestedTheme = root.RequestedTheme,
            Title = localization.Text("Connecting to OBS…"), Content = content,
            CloseButtonText = localization.Text("Cancel")
        };
        bool finished = false;
        dialog.Closing += (_, _) => { if (!finished) cancelled.Cancel(); };
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(100);
        int previous = -1;
        void Tick()
        {
            var seconds = Math.Max(0, (limit - clock.Elapsed).TotalSeconds);
            progress.Value = seconds;
            int number = (int)Math.Ceiling(seconds);
            if (number == previous) return;
            previous = number;
            countdown.Text = string.Format(localization.Text("Time remaining: {0} s"), number);
        }
        timer.Tick += (_, _) => Tick();
        Tick();
        var dismissed = dialog.ShowAsync();
        timer.Start();
        Diagnostics.Record("obs.connect.requested");
        string message;
        string phase;
        bool success = false;
        try
        {
            await attempt(attemptToken.Token);
            message = "Connected to OBS.";
            phase = "confirmed";
            success = true;
        }
        catch (Exception error)
        {
            phase = lifetime.IsCancellationRequested || cancelled.IsCancellationRequested ? "cancelled"
                : deadline.IsCancellationRequested ? "timeout" : "failed";
            message = phase switch
            {
                "cancelled" => "OBS connection cancelled.",
                "timeout" => "OBS connection timed out. Check the WebSocket server and try again.",
                _ => ConnectionErrorMessage(error, manual)
            };
            if (!closed && phase != "cancelled" && client is not null) Offline(error);
            if (!closed && client is not null)
            {
                try { await DisconnectAsync(); }
                catch (Exception cleanup) { Diagnostics.Record("obs.connect.cleanup", cleanup); }
            }
            Diagnostics.Record("obs.connect." + phase, phase == "failed" ? error : null, clock.Elapsed.TotalMilliseconds);
        }
        finally
        {
            timer.Stop();
            finished = true;
        }
        if (success) Diagnostics.Record("obs.connect.confirmed", elapsedMs: clock.Elapsed.TotalMilliseconds);
        string title = phase == "timeout" ? "OBS connection timed out" : "Could not connect to OBS";
        if (!closed && !success)
        {
            connectionIssue = phase switch
            {
                "cancelled" when ConnectionWasLost => null,
                "cancelled" => ("Not connected to OBS", message, InfoBarSeverity.Informational),
                _ => (title, message, InfoBarSeverity.Error)
            };
            if (manual) manualConnection.IsExpanded = true;
            RefreshConnectionPanel();
        }
        if (success || phase == "cancelled" || closed) dialog.Hide();
        else
        {
            dialog.Title = localization.Text(title);
            dialog.CloseButtonText = localization.Text("Close");
            countdown.Visibility = progress.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            outcome.Text = localization.Text(message);
        }
        await dismissed;
    }

    private async Task VerifyConnectionProgressAsync()
    {
        var running = ShowConnectionAttemptAsync(token => Task.Delay(Timeout.InfiniteTimeSpan, token), TimeSpan.FromSeconds(2));
        ContentDialog? displayed = null;
        try
        {
            await UiSmoke.WaitForAsync(() =>
            {
                displayed = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                    .Select(popup => FindDialog(popup.Child)).FirstOrDefault(item => item is not null);
                return displayed is not null;
            });
            var body = (StackPanel)displayed!.Content;
            var countdown = (TextBlock)body.Children[0];
            string first = countdown.Text;
            await UiSmoke.WaitForAsync(() => countdown.Text != first);
            await UiSmoke.WaitForAsync(() => Equals(displayed.Title, localization.Text("OBS connection timed out")));
            if (!Equals(displayed.XamlRoot, root.XamlRoot))
                throw new InvalidOperationException("OBS connection feedback must belong to the Studio Controls window.");
            if (UiSmoke.PreviewDirectory is { } directory)
                await SaveElementAsync(displayed, directory, "obs-connection-timeout.png");
        }
        finally { displayed?.Hide(); }
        await running;
    }

}
