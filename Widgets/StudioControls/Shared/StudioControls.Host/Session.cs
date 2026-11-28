using System.Text.Json;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Host;

internal sealed class MissingSceneException(string scene, int stepIndex)
    : InvalidOperationException($"Step {stepIndex + 1}: scene '{scene}' is missing from the OBS collection.")
{
    internal string Scene => scene;
    internal int StepIndex => stepIndex;
}

internal sealed class Session(bool synthetic) : IAsyncDisposable
{
    // The worker serializes OBS operations. Snapshot/Stop intent and cancellation must still be
    // serviced while OBS is slow. Only short synchronous model updates acquire modelLock.
    private readonly SemaphoreSlim operations = new(1);
    private readonly object modelLock = new();
    private readonly StudioLiveModel model = new();
    private ObsClient? client;
    private StudioService? service;
    private RecordCountdown? cue;
    private string? cueId;
    private RecordingTarget? target;
    private long preflight;

    internal object Snapshot()
    {
        lock (modelLock) return model.Snapshot;
    }

    internal async Task<object?> ExecuteAsync(Request request, CancellationToken token)
    {
        var args = request.Args;
        string Text(string key) => args.GetProperty(key).GetString() ?? throw new ArgumentException(key);
        int Number(string key) => args.GetProperty(key).GetInt32();
        bool Flag(string key) => args.GetProperty(key).GetBoolean();
        T Value<T>(string key) => args.GetProperty(key).Deserialize<T>(Program.Json) ?? throw new ArgumentException(key);

        if (request.Command == "libraryLoad") return model.LoadLibrary(Text("path"), Text("name"));
        if (request.Command == "librarySave") return await model.SaveLibraryAsync(Value<WorkflowLibrary>("library"), token);
        lock (modelLock)
        {
            var player = model.Player;
            switch (request.Command)
            {
                case "commands":
                    bool Option(string key) => args.TryGetProperty(key, out var option) && option.GetBoolean();
                    return model.Commands(Option("connecting"), Option("commandBusy"), Option("takeoverPending"), Option("countdownPending"));
                case "observeTestStatus" when synthetic: model.Observe(Value<StudioStatus>("status")); return model.Snapshot;
                case "confirmTestStop" when synthetic:
                    model.MarkStopSent();
                    model.FinishStop(Value<StudioStatus>("status"));
                    return model.Snapshot;
                case "failTestStop" when synthetic: model.FailStop(Flag("uncertain")); return model.Snapshot;
                case "snapshot": return model.Snapshot;
                case "requestStop": return model.TryRequestStop();
                case "setLibrary": model.SetLibrary(Value<WorkflowLibrary>("library")); return model.Snapshot;
                case "setProject": model.SetProject(Value<ProjectSettings>("project")); return model.Snapshot;
                case "playerStart": player.Start(Value<Workflow>("workflow"), Flag("live")); break;
                case "playerFree": player.StartFree(Number("seconds")); break;
                case "playerStop": player.Stop(Text("reason")); break;
                case "playerNext": player.Next(); break;
                case "playerPause": player.Pause(); break;
                case "playerResume": player.Resume(); break;
                case "playerExtend": player.ExtendCurrent(Number("seconds")); break;
                case "playerTick": player.Tick(); break;
                case "playerConfirm": player.Confirm(args.GetProperty("ticket").GetInt64()); break;
                case "playerFail": player.Fail(args.GetProperty("ticket").GetInt64(), Text("reason")); break;
                case "playerObserve":
                    if (player.Mode == WorkflowMode.Live && player.State is WorkflowState.Running or WorkflowState.Paused &&
                        player.Current?.Scene != Text("scene")) player.Stop("The active OBS scene changed. Playback stopped.");
                    break;
                case "cueBegin": return cueId == Text("id") && cue?.Begin() == true;
                case "cueCancel": return cueId == Text("id") && cue?.Cancel() == true;
            }
            if (request.Command.StartsWith("player", StringComparison.Ordinal))
                return new { player.Mode, player.State, player.Index, player.RemainingSeconds,
                    player.TotalRemainingSeconds, player.Reason, player.Ticket, player.Current };
        }
        await operations.WaitAsync(token);
        bool stopping = request.Command == "stop";
        try
        {
            if (synthetic) throw new InvalidOperationException("Synthetic mode does not contact OBS.");
            if (request.Command == "connect")
            {
                if (client is not null) await client.DisposeAsync();
                service = null;
                client = new(new ObsConnectionSettings("127.0.0.1", Number("port"), Text("password")));
                await client.ConnectAsync(token);
                service = new(client);
                return true;
            }
            var obs = service ?? throw new ObsConnectionException("Connect to OBS first.");
            StudioStatus result;
            switch (request.Command)
            {
                case "status": result = await obs.GetStatusAsync(token); break;
                case "scene": result = await obs.SetSceneAsync(Text("name"), token); break;
                case "start": result = await obs.SetRecordingAsync(true, token); break;
                case "stop":
                    lock (modelLock)
                    {
                        if (model.Snapshot.StopPhase != StopPhase.Requested)
                            throw new InvalidOperationException("A new Stop request is required.");
                        model.MarkStopSent();
                    }
                    result = await obs.SetRecordingAsync(false, token);
                    break;
                case "pause": result = await obs.SetPausedAsync(Flag("paused"), token); break;
                case "mute": result = await obs.SetAudioMutedAsync(Text("name"), Flag("muted"), token); break;
                case "blur": result = await obs.SetBlurEnabledAsync(Flag("enabled"), token); break;
                case "blurIntensity": result = await obs.SetBlurIntensityAsync(Number("intensity"), token); break;
                case "vignette":
                    result = await obs.SetVignetteAsync(Text("key"), Flag("enabled"), args.GetProperty("strength").GetDouble(), token); break;
                case "frame":
                    return await obs.SetScreenFramingAsync(Text("scene"), args.GetProperty("itemId").GetInt64(),
                        args.GetProperty("zoom").GetDouble(), args.GetProperty("x").GetDouble(), args.GetProperty("y").GetDouble(), token);
                case "applyProject":
                    var project = Value<ProjectSettings>("project");
                    lock (modelLock) model.SetProject(project);
                    result = await obs.ApplyProjectSettingsAsync(project, Text("assets"), token); break;
                case "cueTarget":
                    var newCue = new RecordCountdown(client!.ConnectionGeneration, Text("scene"));
                    lock (modelLock) { cue?.Cancel(); cueId = Text("id"); cue = newCue; target = null; }
                    target = await obs.GetRecordingTargetAsync(newCue, token);
                    return true;
                case "cueStart":
                    if (cueId != Text("id") || cue is null || target is null)
                        throw new InvalidOperationException("Recording countdown cancelled.");
                    result = await obs.StartAfterCountdownAsync(cue, target, token); break;
                case "preflight":
                    long session = ++preflight;
                    var scenes = Value<string[]>("scenes");
                    var available = await obs.GetWorkflowScenesAsync(token, scenes, Value<string[]>("transitions"));
                    for (int i = 0; i < scenes.Length; i++)
                        if (!available.Contains(scenes[i])) throw new MissingSceneException(scenes[i], i);
                    var status = await obs.GetStatusAsync(token);
                    lock (modelLock) model.Observe(status);
                    return new { session, status.SceneName, status.IsRecording };
                case "workflowSwitch":
                    if (args.GetProperty("session").GetInt64() != preflight)
                        throw new InvalidOperationException("Check the workflow again.");
                    await obs.SetWorkflowSceneAsync(Text("scene"), Text("expected"), token, Text("transition"));
                    result = await obs.GetStatusAsync(token);
                    if (!result.IsFresh || !result.ConnectionAvailable || result.SceneName != Text("scene"))
                        throw new InvalidOperationException("OBS did not confirm the workflow scene.");
                    break;
                default: throw new InvalidOperationException("Unknown application command.");
            }
            lock (modelLock)
            {
                if (stopping) model.FinishStop(result); else model.Observe(result);
                return new { status = result, liveSnapshot = model.Snapshot };
            }
        }
        catch (Exception e)
        {
            lock (modelLock)
            {
                if (stopping) model.FailStop(e is ObsConnectionException { RequestSent: true } or OperationCanceledException);
                if (e is ObsConnectionException) model.Disconnect();
            }
            if (e is ObsConnectionException)
            {
                if (client is not null) await client.DisposeAsync();
                client = null;
                service = null;
            }
            throw;
        }
        finally { operations.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (client is not null) await client.DisposeAsync();
        operations.Dispose();
    }
}
