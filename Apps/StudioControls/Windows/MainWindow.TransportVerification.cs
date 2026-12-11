using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private async Task VerifyTransportReadingsAsync()
    {
        if (!UiSmoke.Enabled || service is not null || client is not null)
            throw new InvalidOperationException("An isolated transport is required.");
        var size = AppWindow.ClientSize;
        var fake = new LiveDeskTestClient();
        var recording = new StudioStatus { SceneName = "Intro", IsRecording = true, Timecode = "00:12:34.500" };
        try
        {
            languageSelector.SelectedIndex = 0; // Italian, as used in the operator previews.
            SelectTheme("Light", persist: false);
            double scale = root.XamlRoot.RasterizationScale;
            AppWindow.ResizeClient(new((int)(970 * scale), (int)(650 * scale)));
            navigation.SelectedItem = navigation.MenuItems[0];
            connectionIssue = null;
            manualConnection.IsExpanded = false;
            service = new StudioService(fake);
            confirmedEndpoint = "127.0.0.1:4455";
            SetState(recording);
            if (connectionBar.Severity != InfoBarSeverity.Success || !connectionBar.Message.Contains(confirmedEndpoint) ||
                connectionBar.ActionButton != disconnect || recordingReading.Text != "REC  00:12:34" ||
                transportActions.Visibility != Visibility.Visible || reconnectTransport.Visibility == Visibility.Visible)
                throw new InvalidOperationException("Connected recording must identify the endpoint and show REC with its confirmed time.");
            await CaptureAsync("obs-recording.png");
            SetState(recording with { IsPaused = true });
            if (!recordingReading.Text.StartsWith(localization.Text("Paused"), StringComparison.Ordinal))
                throw new InvalidOperationException("Paused recording must be distinguishable from active recording.");

            Offline(new ObsConnectionException("synthetic status loss"));
            if (connectionBar.Severity != InfoBarSeverity.Error || connectionBar.ActionButton != connect ||
                linkReading.Text != localization.Text("OBS link lost") || recordingReading.Text != localization.Text("Recording unconfirmed") ||
                reconnectTransport.Visibility != Visibility.Visible || transportActions.Visibility == Visibility.Visible ||
                sceneReading.Visibility == Visibility.Visible || notice.Text.Contains("synthetic"))
                throw new InvalidOperationException("A lost session must clear stale time and scene and provide a single reconnect action in the footer.");
            await CaptureAsync("obs-lost.png");
            if (UiSmoke.PreviewDirectory is { } directory)
                await SaveElementAsync((FrameworkElement)reconnectTransport.Parent, directory, "transport-lost.png");
            manualConnection.IsExpanded = true;
            await CaptureAsync("obs-manual.png");
            if (fake.StopCalls != 0) throw new InvalidOperationException("Session display changed the OBS recording.");
        }
        finally
        {
            manualConnection.IsExpanded = false;
            service = null;
            confirmedEndpoint = null;
            ConnectionWasLost = false;
            transportErrorType = null;
            AppWindow.ResizeClient(size);
        }

        async Task CaptureAsync(string file)
        {
            if (UiSmoke.PreviewDirectory is not { } directory) return;
            await Task.Delay(360);
            await SaveElementAsync(root, directory, file);
        }
    }
}
