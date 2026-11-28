namespace VibeKit.StudioControls.Core;

public enum StopPhase { Idle, Requested, Sent, Confirmed, Failed, Uncertain }

public sealed record StudioLiveSnapshot(StudioStatus? Status, bool CanStop, bool StopPending,
    StopPhase StopPhase, string? SavedPath, WorkflowStep? CurrentStep, WorkflowStep? NextStep, int RemainingSeconds);

// Each controller owns one session. Native dispatchers serialize player edits and snapshots.
// Stop intent is reserved synchronously, before a worker can wait for OBS or send a request.
public sealed class StudioLiveModel
{
    private readonly object gate = new();
    private StudioStatus? status;
    private StopPhase phase;
    private string? savedPath;
    public WorkflowPlayer Player { get; } = new();
    public WorkflowLibrary? Library { get; private set; }
    public ProjectSettings? Project { get; private set; }

    public void SetLibrary(WorkflowLibrary? value) => Library = value;
    public void SetProject(ProjectSettings? value) => Project = value;
    public StudioStatus? Status { get { lock (gate) return status; } }
    private bool Pending => phase is StopPhase.Requested or StopPhase.Sent;
    private bool CanStop => !Pending && status is { ConnectionAvailable: true, IsRecording: true } &&
        (phase != StopPhase.Uncertain || status.IsFresh);

    public StudioLiveSnapshot Snapshot
    {
        get
        {
            lock (gate) return new(status, CanStop, Pending, phase, savedPath, Player.Current,
                Player.NextStep, Player.RemainingSeconds);
        }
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
            status = value;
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
            status = result;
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
