namespace VibeKit.StudioControls.Core;

public enum StopPhase { Idle, Requested, Sent, Confirmed, Failed, Rejected, Uncertain }

public sealed record LiveCommands(bool CanCommand, bool CanStart, bool CanPause, bool CanStop,
    bool CanTakeOver, IReadOnlyDictionary<string, bool> AudioAvailable)
{
    public bool CanMute(string input) => CanCommand && AudioAvailable.GetValueOrDefault(input);
}

public sealed record StudioLiveSnapshot(StudioStatus? Status, bool CanStop, bool StopPending,
    StopPhase StopPhase, string? SavedPath, WorkflowStep? CurrentStep, WorkflowStep? NextStep, int RemainingSeconds)
{
    public int? FiveMinuteOffsetSeconds { get; init; }
    private StudioStatus? Fresh => Status is { IsFresh: true, ConnectionAvailable: true } ? Status : null;
    public string? OnAirScene => Fresh?.SceneName;
    public string MicrophoneMessage => Fresh is { } status && status.AudioAvailable.GetValueOrDefault("Mic/Aux") &&
        status.AudioMutes.TryGetValue("Mic/Aux", out bool muted)
            ? muted ? "Microphone muted" : "Microphone open" : "Microphone unavailable";

    public string StopMessage => StopPhase switch
    {
        StopPhase.Requested => "Stop requested…",
        StopPhase.Sent => "Stopping recording…",
        StopPhase.Confirmed => "Recording stopped",
        StopPhase.Failed => "Stop was not sent.",
        StopPhase.Rejected => "Stop failed · check OBS",
        StopPhase.Uncertain => "Stop outcome unknown · check OBS",
        _ => ""
    };
}

// Each controller owns one session. Native dispatchers serialize player edits and snapshots.
// Stop intent is reserved synchronously, before a worker can wait for OBS or send a request.
public sealed partial class StudioLiveModel
{
    private readonly object gate = new();
    private StudioStatus? status;
    private StopPhase phase;
    private string? savedPath;
    public WorkflowPlayer Player { get; } = new();
    public WorkflowLibrary? Library { get; private set; }
    public ProjectSettings? Project { get; private set; }

    private string? libraryPath;
    private readonly SemaphoreSlim libraryWrites = new(1, 1);

    public void SetLibrary(WorkflowLibrary? value) => Library = value;

    public WorkflowLibrary LoadLibrary(string path, string name)
    {
        // A second open establishes a new disk revision; never race it against a pending edit.
        if (!libraryWrites.Wait(0)) throw new IOException("The workflow library is being saved.");
        try
        {
            var loaded = WorkflowLibrary.Load(path, name);
            loaded.Validate();
            libraryPath = Path.GetFullPath(path);
            return Library = loaded;
        }
        finally { libraryWrites.Release(); }
    }

    public async Task<WorkflowLibrary> SaveLibraryAsync(WorkflowLibrary candidate, CancellationToken token = default)
    {
        if (!await libraryWrites.WaitAsync(0, token).ConfigureAwait(false))
            throw new IOException("The workflow library is being saved.");
        try
        {
            if (Library is not { } current || libraryPath is null)
                throw new InvalidOperationException("Open the workflow library before editing.");
            // GTK sends edits over IPC. Retain the revision loaded by this session, which
            // is not part of the wire document, so another process cannot be overwritten.
            var edit = current with { Version = candidate.Version, ActiveProjectId = candidate.ActiveProjectId,
                Projects = candidate.Projects };
            await edit.SaveAsync(libraryPath, token).ConfigureAwait(false);
            return Library = edit;
        }
        finally { libraryWrites.Release(); }
    }
    public ProjectSettings LoadProject(string path, string defaultName)
    {
        if (!File.Exists(path)) return DefaultProject(defaultName);
        var loaded = SettingsStore.Load<ProjectSettings>(path);
        SetProject(loaded);
        return loaded;
    }

    public ProjectSettings DefaultProject(string name)
    {
        var defaults = new ProjectSettings { Name = name };
        SetProject(defaults);
        return defaults;
    }

    public void SetProject(ProjectSettings? value)
    {
        value?.Validate();
        Project = value;
    }
    public StudioStatus? Status { get { lock (gate) return status; } }
    private bool Pending => phase is StopPhase.Requested or StopPhase.Sent;
    private bool CanStop => !Pending && status is { ConnectionAvailable: true, IsRecording: true } &&
        (phase != StopPhase.Uncertain || status.IsFresh);

    private static readonly IReadOnlyDictionary<string, bool> NoAudio = new Dictionary<string, bool>();
    private IReadOnlyDictionary<string, bool> confirmedAudio = NoAudio;

    private void UpdateStatus(StudioStatus value)
    {
        status = value;
        confirmedAudio = value is { ConnectionAvailable: true, IsFresh: true }
            ? value.AudioAvailable.Where(input => input.Value && value.AudioMutes.ContainsKey(input.Key))
                .ToDictionary(input => input.Key, _ => true, StringComparer.Ordinal)
            : NoAudio;
    }

    public LiveCommands Commands(bool connecting = false, bool commandBusy = false,
        bool takeoverPending = false, bool countdownPending = false)
    {
        lock (gate)
        {
            bool connected = !connecting && status?.ConnectionAvailable == true;
            bool takeover = connected && !Pending && !takeoverPending;
            bool ready = takeover && !commandBusy;
            return new(ready, ready && !countdownPending && status is { IsRecording: false, IsPaused: false, IsFresh: true },
                ready && status is { IsRecording: true, IsFresh: true }, connected && CanStop, takeover,
                status?.IsFresh == true ? confirmedAudio : NoAudio);
        }
    }

    public StudioLiveSnapshot Snapshot
    {
        get
        {
            lock (gate) return new(status, CanStop, Pending, phase, savedPath, Player.Current,
                Player.NextStep, Player.RemainingSeconds) { FiveMinuteOffsetSeconds = ForecastOffset() };
        }
    }

    private int? ForecastOffset()
    {
        if (Player.Mode != WorkflowMode.Live || status is not { IsRecording: true }) return Player.FiveMinuteOffsetSeconds;
        if (!status.ConnectionAvailable || !status.IsFresh ||
            !TimeSpan.TryParse(status.Timecode, System.Globalization.CultureInfo.InvariantCulture, out var elapsed) ||
            elapsed < TimeSpan.Zero) return null;
        if (status.RecordingClockStamp is { } stamp)
        {
            var age = System.Diagnostics.Stopwatch.GetElapsedTime(stamp);
            if (age > TimeSpan.FromSeconds(6)) return null;
            if (!status.IsPaused) elapsed += age;
        }
        return Player.ProjectedOffset(elapsed);
    }

    public void Observe(StudioStatus value)
    {
        lock (gate)
        {
            if (value is { IsFresh: true, IsRecording: true } && phase == StopPhase.Confirmed)
            {
                phase = StopPhase.Idle;
                savedPath = null;
            }
            UpdateStatus(value);
        }
    }

    public void Disconnect()
    {
        lock (gate)
        {
            if (status is not null) status = status with { IsFresh = false, ConnectionAvailable = false };
            if (Pending) phase = phase == StopPhase.Sent ? StopPhase.Uncertain : StopPhase.Failed;
        }
    }

    public bool TryRequestStop()
    {
        lock (gate)
        {
            if (!CanStop) return false;
            phase = StopPhase.Requested;
            savedPath = null;
            return true;
        }
    }

    public void MarkStopSent()
    {
        lock (gate)
        {
            if (phase != StopPhase.Requested) throw new InvalidOperationException("Stop is no longer pending.");
            phase = StopPhase.Sent;
        }
    }

    public void FinishStop(StudioStatus result)
    {
        lock (gate)
        {
            UpdateStatus(result);
            // A successful StopRecord reply remains authoritative if its follow-up status read failed.
            phase = result.ActionSucceeded || (result.IsFresh && !result.IsRecording) ? StopPhase.Confirmed : StopPhase.Uncertain;
            savedPath = phase == StopPhase.Confirmed ? result.OutputPath : null;
        }
    }

    public void FailStop(bool uncertain)
    {
        lock (gate)
        {
            phase = uncertain ? StopPhase.Uncertain : StopPhase.Failed;
            if (uncertain && status is not null) status = status with { IsFresh = false };
        }
    }

    public static int FirstMissingStep(Workflow flow, IReadOnlySet<string> availableScenes) =>
        Array.FindIndex(flow.Steps, step => !availableScenes.Contains(step.Scene));
}
