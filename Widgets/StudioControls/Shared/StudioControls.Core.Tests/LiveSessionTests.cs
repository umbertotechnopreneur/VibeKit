using System.Diagnostics;
using VibeKit.StudioControls.Core;

internal static class LiveSessionTests
{
    internal static async Task StopDuringSceneChange()
    {
        var model = new StudioLiveModel();
        model.Observe(new StudioStatus { IsRecording = true });
        var sceneAcknowledged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int sends = 0;
        async Task Click()
        {
            if (!model.TryRequestStop()) return;
            await sceneAcknowledged.Task;
            model.MarkStopSent();
            Interlocked.Increment(ref sends);
            model.FinishStop(new StudioStatus { ActionSucceeded = true, OutputPath = "take.mkv" });
        }

        long clicked = Stopwatch.GetTimestamp();
        var first = Click();
        var second = Click();
        var pending = model.Snapshot;
        var feedback = Stopwatch.GetElapsedTime(clicked);
        if (pending.StopPhase != StopPhase.Requested || pending.CanStop || !second.IsCompleted || sends != 0)
            throw new Exception("A busy scene switch must leave a single visible Stop intent.");
        Console.WriteLine($"Stop intent visible to the UI model in {feedback.TotalMilliseconds:F2} ms");
        sceneAcknowledged.SetResult();
        await Task.WhenAll(first, second);
        if (sends != 1 || model.Snapshot is not { StopPhase: StopPhase.Confirmed, SavedPath: "take.mkv", CanStop: false })
            throw new Exception("Expected one Stop dispatch and the confirmed file path.");
    }

    internal static Task DisconnectAfterSend()
    {
        var model = new StudioLiveModel();
        var recording = new StudioStatus { IsRecording = true };
        model.Observe(recording);
        if (!model.TryRequestStop()) throw new Exception("Expected Stop to be available.");
        model.MarkStopSent();
        model.Disconnect();
        if (model.Snapshot.StopPhase != StopPhase.Uncertain || model.TryRequestStop())
            throw new Exception("A missing acknowledgement must prevent an automatic retry.");
        model.Observe(recording with { IsRecording = false });
        if (model.Snapshot.SavedPath != null || model.TryRequestStop())
            throw new Exception("A later status cannot supply the missing recording path.");

        model.Observe(recording);
        model.TryRequestStop();
        model.Disconnect();
        if (model.Snapshot.StopPhase != StopPhase.Failed)
            throw new Exception("Disconnect before dispatch must report that Stop was not sent.");
        return Task.CompletedTask;
    }
}
