using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private readonly ActionStrip transportActions = new();
    private readonly TransportReading linkReading = new("TransportConnection");
    private readonly TransportReading recordingReading = new("TransportRecording");
    private readonly TextBlock sceneReading = new()
    {
        MaxWidth = 300, VerticalAlignment = VerticalAlignment.Center, Tag = NativeLocalization.UserText,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly Button reconnectTransport = new() { Content = "Reconnect" };
    private readonly Button transportDetails = new()
    {
        Content = new FontIcon { Glyph = "\uE946", FontSize = 17 },
        Style = (Style)Application.Current.Resources["SubtleButtonStyle"]
    };
    private readonly TextBlock transportDetailText = Text("");
    private string? transportErrorType;

    private ActionStrip BuildTransportReadings()
    {
        var readings = new ActionStrip();
        readings.Children.Add(linkReading.Face);
        readings.Children.Add(recordingReading.Face);
        readings.Children.Add(sceneReading);
        AutomationProperties.SetAutomationId(reconnectTransport, "TransportReconnect");
        reconnectTransport.Click += async (_, _) =>
        {
            navigation.SelectedItem = navigation.MenuItems[0];
            await ConnectAsync(manual: LastConnectionManual);
        };
        readings.Children.Add(reconnectTransport);
        Help(transportDetails, "OBS connection details");
        AutomationProperties.SetName(transportDetails, "OBS connection details");
        transportDetailText.MaxWidth = 310;
        transportDetails.Flyout = new Flyout { Content = transportDetailText };
        readings.Children.Add(transportDetails);
        localization.LanguageChanged += RenderTransportStatus;
        return readings;
    }

    private void RenderTransportStatus()
    {
        var snapshot = liveModel.Snapshot;
        var observed = snapshot.Status;
        bool connected = observed?.ConnectionAvailable == true;
        bool lost = !connecting && !connected && ConnectionWasLost;
        bool fresh = observed is { ConnectionAvailable: true, IsFresh: true };
        string link = connecting ? "Connecting to OBS…" : lost ? "OBS link lost" : connected ? "OBS online" : "OBS offline";
        linkReading.Set(localization.Text(link), connecting ? Symbol.Sync : lost ? Symbol.Important : connected ? Symbol.Link : Symbol.Cancel,
            lost ? "Alert" : connected ? "Good" : "Idle");

        bool uncertain = observed is not null && !fresh;
        bool pendingCue = recordingCue?.IsPending == true;
        var (label, glyph, tone) = uncertain ? ("Recording unconfirmed", Symbol.Help, "Warning")
            : pendingCue ? ("Recording countdown", Symbol.Clock, "Warning")
            : observed?.IsPaused == true ? ("Paused", Symbol.Pause, "Warning")
            : observed?.IsRecording == true ? ("REC", Symbol.Video, "Alert")
            : ("Ready · not recording", Symbol.Stop, "Idle");
        string reading = localization.Text(label);
        if (fresh && observed!.IsRecording && !string.IsNullOrWhiteSpace(observed.Timecode))
            reading += "  " + observed.Timecode.Split('.')[0];
        recordingReading.Set(reading, glyph, tone, recording: fresh && observed is { IsRecording: true, IsPaused: false } && !pendingCue);
        recordingReading.Face.Visibility = observed is null ? Visibility.Collapsed : Visibility.Visible;
        sceneReading.Text = snapshot.OnAirScene is { Length: > 0 } scene ? SceneTitle(scene) : "";
        sceneReading.Visibility = sceneReading.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        reconnectTransport.Visibility = !connecting && !connected && observed is not null ? Visibility.Visible : Visibility.Collapsed;
        reconnectTransport.IsEnabled = !commandBusy && !stopPending;
        transportDetails.Visibility = uncertain || lost ? Visibility.Visible : Visibility.Collapsed;
        transportDetailText.Text = localization.Text("Check recording directly in OBS. Reconnect to read its current state.")
            + (transportErrorType is { } cause ? "\n\nWebSocket · " + cause : "");
        transportActions.Visibility = connected || pendingCue ? Visibility.Visible : Visibility.Collapsed;
        timerFace?.ShowObsStatus();
    }

    private sealed class TransportReading
    {
        private readonly SymbolIcon icon = new();
        private readonly Microsoft.UI.Xaml.Shapes.Ellipse recordLight = new()
        {
            Width = 13, Height = 13, Visibility = Visibility.Collapsed,
            Style = (Style)Application.Current.Resources["TransportRecordingLight"]
        };
        private readonly TextBlock caption = new()
        {
            FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap, Tag = NativeLocalization.UserText
        };
        private string? currentTone;
        internal string Text => caption.Text;
        internal Border Face { get; } = new() { CornerRadius = new(6), Padding = new(10, 5, 10, 5) };

        internal TransportReading(string automationId)
        {
            var row = Row();
            row.Spacing = 7;
            row.Children.Add(icon);
            row.Children.Add(recordLight);
            row.Children.Add(caption);
            Face.Child = row;
            AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
            AutomationProperties.SetAutomationId(caption, automationId);
        }

        internal void Set(string text, Symbol symbol, string tone, bool recording = false)
        {
            if (caption.Text != text) caption.Text = text;
            if (icon.Symbol != symbol) icon.Symbol = symbol;
            icon.Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
            recordLight.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
            if (currentTone == tone) return;
            currentTone = tone;
            Face.Style = (Style)Application.Current.Resources["Transport" + tone];
            icon.Style = (Style)Application.Current.Resources["TransportGlyph" + tone];
        }
    }
}
