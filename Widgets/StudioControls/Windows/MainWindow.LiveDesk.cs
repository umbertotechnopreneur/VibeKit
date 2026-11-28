using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private readonly TextBlock onAirScene = Heading("—"), nextDeskScene = Heading("—"), remainingDeskTime = Heading("—");
    private readonly TextBlock deskMic = Text("Microphone unavailable"), checkResult = Text("");
    private readonly TextBlock stopReceipt = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, IsTextSelectionEnabled = true };
    private readonly Button checkWorkflow = new() { Content = "Check workflow" }, reviewStep = new() { Content = "Review step" };
    private readonly Button deskPlay = new() { Content = "Play in OBS" }, deskHideVideo = new() { Content = "Hide video" };
    private readonly Button deskPause = new(), deskNext = new() { Content = "Next" }, deskEndWorkflow = new() { Content = "Stop workflow" };
    private Workflow? checkedFlow;
    private int missingStep = -1;

    private FrameworkElement BuildLiveDesk()
    {
        var panel = Column(12);
        onAirScene.FontSize = 28;
        nextDeskScene.FontSize = 22;
        remainingDeskTime.FontSize = 38;
        panel.Children.Add(ResponsiveColumns(520, 3, Card(Heading("On air"), onAirScene),
            Card(Heading("Next scene"), nextDeskScene), Card(Heading("Remaining"), remainingDeskTime)));

        var controls = new ActionStrip();
        deskPlay.Click += async (_, _) => await StartWorkflowAsync(true);
        ActionHelp(deskPlay, "Play in OBS");
        controls.Children.Add(deskPlay);
        WireTransport(controls, deskPause, deskNext, deskEndWorkflow);
        deskHideVideo.Click += async (_, _) => await SelectSceneAsync("Privacy");
        Help(deskHideVideo, "Scene changes use OBS’s configured transition. Privacy hides video; audio keeps its current mute state.");
        controls.Children.Add(deskHideVideo);
        panel.Children.Add(Card(controls, deskMic));

        var preparation = new ActionStrip();
        Help(checkWorkflow, "Run workflow checks without switching scenes or starting recording.");
        checkWorkflow.Click += async (_, _) => await StartWorkflowAsync(true, checkOnly: true);
        reviewStep.Click += async (_, _) =>
        {
            if (CurrentWorkflow is not { } flow || flow != checkedFlow || missingStep < 0 || missingStep >= flow.Steps.Length) return;
            navigation.SelectedItem = workflowPage;
            await OpenWorkflowDialogAsync(() => EditStepAsync(flow, missingStep));
        };
        preparation.Children.Add(checkWorkflow);
        preparation.Children.Add(reviewStep);
        panel.Children.Add(Card(preparation, checkResult));
        AutomationProperties.SetLiveSetting(stopReceipt, AutomationLiveSetting.Assertive);
        return panel;
    }

    private LiveCommands AvailableCommands => liveModel.Commands(connecting, commandBusy, manualTakeoverPending, recordingCue?.IsPending == true);

    private async Task SelectSceneAsync(string name)
    {
        if (!AvailableCommands.CanTakeOver) return;
        bool takeover = LiveCheckActive || name == "Privacy";
        InterruptLivePlayback("Manual scene selection.");
        await CommandAsync("scene", token => service!.SetSceneAsync(name, token), takeover);
    }

    private void UpdateDeskControls()
    {
        deskPlay.IsEnabled = checkWorkflow.IsEnabled = live.IsEnabled;
        deskPause.Content = player.State == WorkflowState.Paused ? "Resume" : "Pause";
        deskPause.IsEnabled = pauseWorkflow.IsEnabled;
        deskNext.IsEnabled = nextWorkflow.IsEnabled;
        deskEndWorkflow.IsEnabled = stopWorkflow.IsEnabled;
        deskHideVideo.IsEnabled = service is not null && AvailableCommands.CanTakeOver;
        bool showResult = checkedFlow is not null && ReferenceEquals(checkedFlow, CurrentWorkflow);
        checkResult.Visibility = showResult ? Visibility.Visible : Visibility.Collapsed;
        reviewStep.Visibility = showResult && missingStep >= 0 ? Visibility.Visible : Visibility.Collapsed;
        reviewStep.IsEnabled = !PlaybackActive;
    }

    private void RefreshDeskReadings()
    {
        var snapshot = liveModel.Snapshot;
        var observed = snapshot.Status is { ConnectionAvailable: true, IsFresh: true } fresh ? fresh : null;
        onAirScene.Text = observed is null ? "—" : SceneTitle(observed.SceneName);
        string? next = PlaybackActive ? snapshot.NextStep?.Scene : CurrentWorkflow?.Steps.FirstOrDefault()?.Scene;
        nextDeskScene.Text = next is null ? "—" : SceneTitle(next);
        remainingDeskTime.Text = PlaybackActive ? ClockText(snapshot.RemainingSeconds) : "—";
        deskMic.Text = observed is not null && observed.AudioAvailable.GetValueOrDefault("Mic/Aux")
            && observed.AudioMutes.TryGetValue("Mic/Aux", out bool muted)
            ? muted ? "Microphone muted" : "Microphone open" : "Microphone unavailable";
    }

    private void RefreshStopReceipt()
    {
        var snapshot = liveModel.Snapshot;
        string text = snapshot.StopPhase switch
        {
            StopPhase.Requested => localization.Text("Stop requested…"),
            StopPhase.Sent => localization.Text("Stopping recording…"),
            StopPhase.Confirmed => localization.Text("Recording stopped") +
                (string.IsNullOrWhiteSpace(snapshot.SavedPath) ? "" : " · " + snapshot.SavedPath),
            StopPhase.Failed => localization.Text("Stop failed · check OBS"),
            StopPhase.Uncertain => localization.Text("Stop outcome unknown · check OBS"),
            _ => ""
        };
        if (stopReceipt.Text != text) stopReceipt.Text = text;
        stopReceipt.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
