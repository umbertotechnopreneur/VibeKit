/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; workspace-scoped document find operations
 * Human guidance: keep document search state and cancellation outside the window
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;

namespace MarkVibe.Windows;

/// <summary>Identifies a renderer find operation on a specific workspace document and surface.</summary>
internal sealed record DesktopFindRequest(string WorkspaceId, string Path, string View, string Query,
    int Direction = 0, int Index = 0, bool Excerpts = true);

/// <summary>Owns search state transitions and accepts results only for the current document and request.</summary>
internal sealed class DesktopFindService(DesktopWorkspaceModel model) : IDisposable
{
    private DocumentFindState State => model.Find;
    private CancellationTokenSource? _pending;

    /// <summary>Publishes cleared or accepted results synchronously on the owning UI dispatcher.</summary>
    internal event Action<DocumentFindResult, bool>? ResultsChanged;

    /// <summary>Opens the selected surface and identifies an existing query that needs to be issued there.</summary>
    internal bool TryOpen(FileMenuTarget? selected, out bool searchAgain)
    {
        searchAgain = false;
        if (model.Workspace is not { Document: { } document } workspace || model.View == "map" ||
            selected != null && (selected.WorkspaceId != workspace.Info.Id || selected.Path != document.Path ||
                selected.Fingerprint.Length > 0 && selected.Fingerprint != document.Fingerprint))
        {
            return false;
        }
        var target = selected ?? new(workspace.Info.Id, document.Path, document.Title,
            Fingerprint: document.Fingerprint, View: State.IsOpen ? State.View : model.View);
        var view = target.View == "source" ? "source" : "read";
        var changed = State.Target is { } previous && (previous.WorkspaceId != target.WorkspaceId ||
            previous.Path != target.Path || previous.Fingerprint != target.Fingerprint || State.View != view);
        State.Target = target;
        State.View = view;
        if (changed)
        {
            ResetResults();
            searchAgain = State.Query.Length > 0;
        }
        return true;
    }

    /// <summary>Invalidates the old query immediately, including any results awaiting a renderer response.</summary>
    internal bool SetQuery(string text)
    {
        if (!State.IsOpen)
        {
            return false;
        }
        State.Query = text;
        ResetResults();
        return true;
    }

    /// <summary>Runs the latest search and returns its accepted revision for follow-up selection.</summary>
    internal async Task<int?> SearchAsync(Func<DesktopFindRequest, CancellationToken, Task<DocumentFindResult?>> render,
        CancellationToken token, bool debounce, int direction, int index)
    {
        if (State.Target is not { } target || model.Workspace is not { Document: { } document } workspace ||
            target.WorkspaceId != workspace.Info.Id || target.Path != document.Path || model.View == "map")
        {
            return null;
        }
        var revision = ++State.Revision;
        _pending?.Cancel();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _pending = cancellation;
        var view = model.View;
        var request = new DesktopFindRequest(target.WorkspaceId, target.Path, State.View, State.Query, direction, index);
        try
        {
            if (debounce)
            {
                await Task.Delay(120, cancellation.Token);
            }
            if (!IsCurrent())
            {
                return null;
            }
            var result = await render(request, cancellation.Token);
            if (result == null || !IsCurrent())
            {
                return null;
            }
            State.Current = result.Current;
            State.Total = result.Total;
            ResultsChanged?.Invoke(result, !string.IsNullOrWhiteSpace(request.Query));
            return revision;
        }
        catch (Exception) when (!IsCurrent())
        {
            // A retired renderer request cannot report an error on its replacement.
            return null;
        }
        finally
        {
            if (ReferenceEquals(_pending, cancellation)) { _pending = null; }
        }

        // A refresh can replace a revision at the same workspace path during debounce or dispatch.
        bool IsCurrent() => !cancellation.IsCancellationRequested && State.Revision == revision &&
            model.Workspace == workspace && ReferenceEquals(model.Document, document) && model.View == view;
    }

    /// <summary>Ends the session and captures the previous renderer target so its highlights can be cleared.</summary>
    internal DesktopFindRequest? Close()
    {
        if (State.Target is not { } target)
        {
            return null;
        }
        var clear = new DesktopFindRequest(target.WorkspaceId, target.Path, State.View, "", Excerpts: false);
        State.Target = null;
        State.Query = "";
        ResetResults();
        return clear;
    }

    /// <summary>Resets accepted counts and retires the pending request before publishing the empty projection.</summary>
    private void ResetResults()
    {
        State.Revision++;
        _pending?.Cancel();
        State.Current = State.Total = 0;
        ResultsChanged?.Invoke(new(0, 0), false);
    }

    /// <summary>Cancels the window's active search; its operation releases the linked token in its own finally.</summary>
    public void Dispose() => _pending?.Cancel();
}
