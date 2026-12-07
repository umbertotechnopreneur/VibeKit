using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private long? heldTakeTicket;
    private bool takeCommandPending;
    private bool PrivacyActive => service?.CanRestorePrivacy == true;
    private bool CanTogglePrivacy => state is { ConnectionAvailable: true, IsFresh: true } &&
        AvailableCommands.CanTakeOver && !commandBusy && (PrivacyActive || state.SceneName != "Privacy");

    private bool CanToggleTakePause => !takeCommandPending && !checkingScenes && !sendingScene &&
        (PlaybackActive
            ? player.State is WorkflowState.Running or WorkflowState.Paused &&
                (player.Mode != WorkflowMode.Live || state is { ConnectionAvailable: true, IsFresh: true } &&
                    (!state.IsRecording || AvailableCommands.CanPause))
            : AvailableCommands.CanPause);

    private bool LiveRecordingWorkflow => LiveCheckActive && state?.IsRecording == true;
    private string PauseLabel(bool paused) => LiveRecordingWorkflow
        ? paused ? "Resume recording and workflow" : "Pause recording and workflow"
        : paused ? "Resume" : "Pause";

    private void PauseHelp(Button button, bool paused, bool workflow)
    {
        if (LiveRecordingWorkflow) Help(button, PauseLabel(paused));
        else ActionHelp(button, workflow ? paused ? "Resume workflow" : "Pause workflow"
            : paused ? "Resume recording" : "Pause recording");
    }

    private async Task ToggleTakePauseAsync()
    {
        if (!CanToggleTakePause) return;
        if (!PlaybackActive || (player.Mode == WorkflowMode.Live && state?.IsRecording == true))
        {
            await ToggleRecordingPauseAsync();
            return;
        }
        if (player.State == WorkflowState.Paused) player.Resume();
        else player.Pause();
        RefreshPlayback();
    }

    private async Task ToggleRecordingPauseAsync()
    {
        if (takeCommandPending || !AvailableCommands.CanPause || state is not { } observed || service is not { } connected) return;
        bool hold = !observed.IsPaused;
        if (!LiveCheckActive)
        {
            await CommandAsync("record.pause", token => connected.SetPausedAsync(hold, token));
            return;
        }
        if (!CanToggleTakePause || player.Current is not { } step || playbackCancellation is not { } playback) return;
        long ticket = player.Ticket;
        if (!hold && heldTakeTicket != ticket) return;
        if (hold)
        {
            player.Pause();
            heldTakeTicket = ticket;
        }
        takeCommandPending = true;
        RefreshPlayback();
        bool confirmed = false;
        try
        {
            await CommandAsync("record.pause", async token =>
            {
                using var request = CancellationTokenSource.CreateLinkedTokenSource(token, playback.Token);
                var status = await connected.SetTakePausedAsync(hold, step.Scene, request.Token);
                confirmed = true;
                return status;
            }, takeover: true);
            if (player.Ticket != ticket || closed) return;
            if (!confirmed || state is not { IsFresh: true, ConnectionAvailable: true, IsRecording: true } ||
                state.IsPaused != hold || state.SceneName != step.Scene)
                StopWorkflow("Recording state changed. Check OBS.");
            else if (!hold)
            {
                heldTakeTicket = null;
                player.Resume();
            }
        }
        finally
        {
            takeCommandPending = false;
            if (!closed) { RefreshPlayback(); UpdateEnabled(state?.ConnectionAvailable == true); }
        }
    }

    private async Task TogglePrivacyAsync()
    {
        if (!CanTogglePrivacy || service is not { } connected) return;
        bool enter = !PrivacyActive;
        CancelRecordingCue();
        InterruptLivePlayback("Manual control.");
        await CommandAsync("scene", token => connected.SetPrivacyAsync(enter, token), takeover: true);
    }
}
