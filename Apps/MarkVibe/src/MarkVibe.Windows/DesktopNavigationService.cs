/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared document and view navigation cancellation; 2026-12-04
 * Human guidance: centralize per-window operation state in scoped services
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
namespace MarkVibe.Windows;

/// <summary>Coordinates superseding navigation operations on the owning window's application thread.</summary>
internal sealed class DesktopNavigationService
{
    private CancellationTokenSource? _active;

    /// <summary>Indicates whether the most recent navigation still owns the operation slot.</summary>
    internal bool IsBusy => _active != null;

    /// <summary>Cancels the active transition before a workspace-wide operation takes over.</summary>
    internal void Cancel() => _active?.Cancel();

    /// <summary>Supersedes the previous transition and releases the slot only if this caller still owns it.</summary>
    internal async Task RunLatestAsync(Func<CancellationToken, Task> operation, CancellationToken token)
    {
        var previous = _active;
        using var current = CancellationTokenSource.CreateLinkedTokenSource(token);
        // Publish ownership before cancellation can run another caller synchronously.
        _active = current;
        try
        {
            previous?.Cancel();
            current.Token.ThrowIfCancellationRequested();
            await operation(current.Token);
        }
        finally
        {
            if (ReferenceEquals(_active, current))
            {
                _active = null;
            }
        }
    }
}
