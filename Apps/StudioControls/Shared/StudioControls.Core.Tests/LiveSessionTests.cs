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

    internal static async Task SharedLibraryRevisions()
    {
        string folder = Directory.CreateTempSubdirectory("studio-live-library-").FullName;
        try
        {
            var first = new StudioLiveModel();
            var second = new StudioLiveModel();
            string path = Path.Combine(folder, "workflows.json");
            var original = first.LoadLibrary(path, "First");
            await first.SaveLibraryAsync(original);
            var stale = second.LoadLibrary(path, "Ignored");
            var changed = original with { Projects = [original.Projects[0] with { Name = "Revised" }] };
            await first.SaveLibraryAsync(changed);
            try { await second.SaveLibraryAsync(stale); }
            catch (IOException)
            {
                if (second.Library != stale || first.Library!.Projects.Single().Name != "Revised")
                    throw new Exception("A rejected edit changed the shared session.");
                return;
            }
            throw new Exception("An out-of-date library editor overwrote another session.");
        }
        finally { Directory.Delete(folder, true); }
    }

    internal static Task CommandAvailability()
    {
        var model = new StudioLiveModel();
        if (model.Commands().CanCommand) throw new Exception("Offline commands must be unavailable.");
        var recording = new StudioStatus { IsRecording = true,
            AudioAvailable = new Dictionary<string, bool> { ["Mic/Aux"] = true, ["Unknown mute state"] = true },
            AudioMutes = new Dictionary<string, bool> { ["Mic/Aux"] = false } };
        model.Observe(recording);
        if (model.Commands(commandBusy: true) is not { CanStop: true, CanTakeOver: true, CanCommand: false })
            throw new Exception("Stop must remain available while a command is in flight.");
        if (!model.Commands().CanMute("Mic/Aux") || model.Commands().CanMute("Unknown input"))
            throw new Exception("Audio controls must reflect OBS capabilities.");
        if (model.Commands().CanMute("Unknown mute state"))
            throw new Exception("A known input with unknown mute state cannot be toggled.");
        model.Observe(recording with { IsFresh = false });
        if (model.Commands().CanPause || model.Commands().CanMute("Mic/Aux") || !model.Commands().CanStop)
            throw new Exception("Stale status must preserve Stop while disabling both toggles.");
        model.TryRequestStop();
        if (model.Commands() is not { CanStop: false, CanStart: false, CanCommand: false, CanTakeOver: false })
            throw new Exception("Ordinary commands must yield to a pending Stop.");
        return Task.CompletedTask;
    }

    internal static async Task RejectedStop()
    {
        var model = new StudioLiveModel();
        model.Observe(new StudioStatus { IsRecording = true });
        var obs = new FakeObs { Handle = (type, _) => type == "StopRecord"
            ? throw new ObsRequestException(type, 504) : null };
        if (!model.TryRequestStop()) throw new Exception("Expected to reserve Stop.");
        try { await model.ExecuteRequestedStopAsync(new StudioService(obs), CancellationToken.None); }
        catch (ObsRequestException)
        {
            if (model.Snapshot is not { StopPhase: StopPhase.Rejected, StopMessage: "Stop failed · check OBS",
                SavedPath: null }) throw new Exception("An OBS rejection must be distinguished from an unsent Stop.");
            return;
        }
        throw new Exception("Expected OBS to reject the command.");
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
