using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    // Exercises the visible transport buttons without opening a websocket, capture device or OBS.
    private async Task VerifyLiveDeskAsync()
    {
        if (!UiSmoke.Enabled || service is not null || client is not null)
            throw new InvalidOperationException("An isolated transport is required.");
        var fake = new LiveDeskTestClient();
        var recording = new StudioStatus
        {
            SceneName = "Software Demo", IsRecording = true,
            AudioAvailable = new Dictionary<string, bool> { ["Mic/Aux"] = true },
            AudioMutes = new Dictionary<string, bool> { ["Mic/Aux"] = false }
        };
        try
        {
            service = new StudioService(fake);
            SetState(recording);
            navigation.SelectedItem = deskPage;
            await UiSmoke.WaitForAsync(() => deskMic.IsLoaded && deskMic.ActualWidth > 0);
            if (onAirScene.Text != SceneTitle(recording.SceneName) || deskMic.Text != localization.Text("Microphone open"))
                throw new InvalidOperationException("The live desk lost the confirmed scene or microphone state.");

            UiSmoke.Invoke(checkWorkflow);
            await UiSmoke.WaitForAsync(() => !checkingScenes && reviewStep.Visibility == Visibility.Visible);
            if (missingStep != 1 || checkedFlow != CurrentWorkflow || fake.StopCalls != 0 || PlaybackActive)
                throw new InvalidOperationException("Read-only preflight did not identify the missing second step.");

            if (UiSmoke.PreviewDirectory is { } previews)
                await SaveElementAsync(root, previews, "live-desk-preflight.png");

            ContentDialog? editStep = null;
            UiSmoke.Invoke(reviewStep);
            await UiSmoke.WaitForAsync(() =>
            {
                editStep = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                    .Select(popup => FindDialog(popup.Child)).FirstOrDefault(dialog => dialog is not null);
                return editStep is not null;
            });
            try
            {
                if (!ReferenceEquals(navigation.SelectedItem, workflowPage) || editStep!.Content is not StackPanel body ||
                    body.Children.FirstOrDefault() is not TextBlock heading || heading.Text != SceneTitle("Thank you"))
                    throw new InvalidOperationException("Review step opened the wrong scene.");
            }
            finally { editStep!.Hide(); }
            await UiSmoke.WaitForAsync(() => !workflowDialogOpen);
            navigation.SelectedItem = deskPage;

            var sceneReply = new TaskCompletionSource<StudioStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
            var changeScene = CommandAsync("scene", _ => sceneReply.Task);
            var clock = Stopwatch.StartNew();
            UiSmoke.Invoke(stop);
            long feedbackMilliseconds = clock.ElapsedMilliseconds;
            if (liveModel.Snapshot.StopPhase != StopPhase.Requested || stopReceipt.Visibility != Visibility.Visible || stop.IsEnabled)
                throw new InvalidOperationException("Stop must acknowledge the operator before waiting for an active scene command.");
            await StopRecordingAsync();
            sceneReply.SetResult(recording);
            await changeScene;
            await UiSmoke.WaitForAsync(() => liveModel.Snapshot.StopPhase == StopPhase.Confirmed);
            SetState(new StudioStatus { SceneName = "Intro" });
            if (fake.StopCalls != 1 || !stopReceipt.Text.Contains("synthetic-video.mkv", StringComparison.Ordinal))
                throw new InvalidOperationException("Stop was duplicated or its saved path disappeared on refresh.");
            UiSmoke.StopFeedbackMilliseconds = feedbackMilliseconds;

            fake.DropStopResponse = true;
            SetState(recording);
            UiSmoke.Invoke(stop);
            await UiSmoke.WaitForAsync(() => liveModel.Snapshot.StopPhase == StopPhase.Uncertain);
            if (stop.IsEnabled || record.IsEnabled || deskHideVideo.IsEnabled || audioButtons["Mic/Aux"].IsEnabled ||
                !stopReceipt.Text.Contains(localization.Text("Stop outcome unknown · check OBS")))
                throw new InvalidOperationException("A lost Stop reply must remain visibly uncertain and disable replay.");
            if (UiSmoke.PreviewDirectory is { } directory)
            {
                // Let native visual-state transitions finish before recording the disabled controls.
                await Task.Delay(350);
                await SaveElementAsync(root, directory, "live-desk-uncertain.png");
            }
        }
        finally
        {
            service = null;
            liveModel.Disconnect();
            UpdateEnabled(false);
        }
    }

    private static ContentDialog? FindDialog(DependencyObject? element)
    {
        if (element is null || element is ContentDialog) return element as ContentDialog;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
            if (FindDialog(VisualTreeHelper.GetChild(element, index)) is { } dialog) return dialog;
        return null;
    }

    private sealed class LiveDeskTestClient : IObsClient
    {
        public long ConnectionGeneration => 1;
        public int StopCalls { get; private set; }
        public bool DropStopResponse { get; set; }
        public Task<JsonElement> CallAsync(string requestType, object? data = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (requestType == "StopRecord")
            {
                StopCalls++;
                if (DropStopResponse) throw new ObsConnectionException("Synthetic response loss.", requestSent: true);
                return Task.FromResult(JsonSerializer.SerializeToElement(new { outputPath = "synthetic-video.mkv" }));
            }
            object result = requestType switch
            {
                "GetSceneCollectionList" => new { currentSceneCollectionName = "Test" },
                "GetSceneList" => new { currentProgramSceneName = "Intro", scenes = new[] { new { sceneName = "Intro", sceneUuid = "intro-id" } } },
                "GetSceneTransitionList" => new { transitions = new[] { new { transitionName = "Fade", transitionKind = "fade_transition" } } },
                "GetRecordStatus" => new { outputActive = StopCalls == 0, outputPaused = false },
                "GetCurrentProgramScene" => new { currentProgramSceneName = "Intro" },
                "GetInputMute" => new { inputMuted = false },
                "GetSceneItemList" => new { sceneItems = Array.Empty<object>() },
                "GetSourceFilterList" => new { filters = Array.Empty<object>() },
                _ => throw new InvalidOperationException($"Unexpected test request {requestType}.")
            };
            return Task.FromResult(JsonSerializer.SerializeToElement(result));
        }
    }
}
