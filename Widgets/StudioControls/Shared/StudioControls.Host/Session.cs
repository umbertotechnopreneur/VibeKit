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
    private long commandEpoch;

    private long presentationRevision;

    internal object? Presentation(string command)
    {
        // Timing ticks only update the player projection returned to GTK. Command availability
        // changes on OBS observations, admission, completion or failure, not on every timer tick.
        if (command.StartsWith("player", StringComparison.Ordinal) ||
            command is "loadProject" or "defaultProject" or "validateProject") return null;
        lock (modelLock)
        {
            var commands = Enumerable.Range(0, 16).Select(mask =>
                model.Commands((mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0, (mask & 8) != 0)).ToArray();
            return new { revision = ++presentationRevision, snapshot = model.Snapshot, commands };
        }
    }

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

        long admittedEpoch;
        bool mutation = request.Command is "scene" or "start" or "pause" or "mute" or "blur" or "blurIntensity"
            or "privacy" or "takePause" or "vignette" or "frame" or "applyProject" or "cueStart" or "workflowSwitch";
        if (request.Command == "defaultProject") return model.DefaultProject(Text("name"));
        if (request.Command == "loadProject") return model.LoadProject(Text("path"), Text("name"));
        if (request.Command == "validateProject")
        {
            var draft = Value<ProjectSettings>("project");
            draft.Validate();
            return draft;
        }
        if (request.Command == "loadPreferences") return model.LoadPreferences(Text("path"));
        if (request.Command == "saveTimer") return await model.SaveTimerAsync(Value<TimerSettings>("timer"), token);
        if (request.Command == "savePreset") return await model.SavePresetAsync(Text("name"), Value<Framing>("frame"), token);
        if (request.Command == "selectWorkflow") return model.SelectWorkflow(args.GetProperty("id").GetString());
        if (request.Command == "libraryLoad") return model.LoadLibrary(Text("path"), Text("name"));
        if (request.Command == "libraryEdit")
        {
            var draft = LibraryDraft.Open(Value<WorkflowLibrary>("library"),
                args.TryGetProperty("workflowId", out var selected) ? selected.GetString() : null);
            var edited = draft.Apply(Value<LibraryEdit>("edit"));
            return new { edited.Library, edited.WorkflowId };
        }
        if (request.Command == "librarySave") return await model.SaveLibraryAsync(Value<WorkflowLibrary>("library"), token);
        lock (modelLock)
        {
            admittedEpoch = commandEpoch;
            if (mutation && model.Snapshot.StopPending)
                throw new InvalidOperationException("Stop takes priority over this command.");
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
                case "requestStop":
                    if (!model.TryRequestStop()) return false;
                    commandEpoch++;
                    return true;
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
                    player.TotalRemainingSeconds, player.Reason, player.Ticket, player.Current,
                    model.Snapshot.FiveMinuteOffsetSeconds, MicrophoneLevel = service?.GetMicrophoneLevel(model.Status) };
        }
        bool stopping = request.Command == "stop";
        try { await operations.WaitAsync(token); }
        catch (OperationCanceledException) when (stopping)
        {
            model.FailStop(false);
            throw;
        }
        try
        {
            // A request may have been queued before Stop and acquire the slot after Stop
            // has already finished. Its admission epoch prevents sending that stale mutation.
            lock (modelLock)
                if (mutation && (admittedEpoch != commandEpoch || model.Snapshot.StopPending))
                    throw new InvalidOperationException("Stop superseded the queued command.");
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
                case "retake": return await obs.MarkRetakeAsync(token);
                case "scene": result = await obs.SetSceneAsync(Text("name"), token); break;
                case "start": result = await obs.SetRecordingAsync(true, token); break;
                case "stop":
                    result = await model.ExecuteRequestedStopAsync(obs, token);
                    break;
                case "pause": result = await obs.SetPausedAsync(Flag("paused"), token); break;
                case "takePause": result = await obs.SetTakePausedAsync(Flag("paused"), Text("scene"), token); break;
                case "privacy": result = await obs.SetPrivacyAsync(Flag("enabled"), token); break;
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
                    var start = obs.CheckedWorkflowStart;
                    return new { session, sceneName = start.Scene, isRecording = start.Recording };
                case "workflowSwitch":
                    if (args.GetProperty("session").GetInt64() != preflight)
                        throw new InvalidOperationException("Check the workflow again.");
                    string scene = Text("scene");
                    bool recording = await obs.SetWorkflowSceneAsync(scene, Text("expected"), token, Text("transition"));
                    return new { sceneName = scene, isRecording = recording };
                default: throw new InvalidOperationException("Unknown application command.");
            }
            lock (modelLock)
            {
                if (!stopping) model.Observe(result);
                return new { status = result, liveSnapshot = model.Snapshot };
            }
        }
        catch (Exception e)
        {
            lock (modelLock)
            {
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
