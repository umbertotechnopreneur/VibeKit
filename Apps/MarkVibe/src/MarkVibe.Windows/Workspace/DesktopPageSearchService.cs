/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; scoped workspace content searches
 * Human guidance: keep application state and work outside the window
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;

namespace MarkVibe.Windows;

/// <summary>Tracks progress and ordered results for one query and one workspace content revision.</summary>
internal sealed class DesktopPageSearch(DesktopWorkspace workspace, string query)
{
    private IReadOnlyList<DocumentCard>? _catalogCards;
    private IReadOnlyList<DocumentCard> _matchingCards = [];
    internal DesktopWorkspace Workspace { get; } = workspace;
    internal string Query { get; } = query;
    internal long Revision { get; } = workspace.ContentRevision;
    internal int Total { get; } = workspace.Catalog.DocumentCount;
    internal int Processed { get; set; }
    internal bool IsRunning { get; set; } = true;
    internal WorkspacePageMatches? Matches { get; set; }

    /// <summary>Projects matched paths onto the latest catalog metadata and preserves its document order.</summary>
    internal IReadOnlyList<DocumentCard> MatchingCards(IReadOnlyList<DocumentCard> cards)
    {
        if (Matches is not { } matches)
        {
            return [];
        }
        if (!ReferenceEquals(_catalogCards, cards))
        {
            _matchingCards = cards.Where(card => matches.Paths.Contains(card.Path)).ToArray();
            _catalogCards = cards;
        }
        return _matchingCards;
    }
}

/// <summary>Owns debouncing, cancellation and publication of the current window's workspace search on its UI thread.</summary>
internal sealed class DesktopPageSearchService(DesktopWorkspaceModel model) : IDisposable
{
    private CancellationTokenSource? _active;
    private bool _disposed;
    internal DesktopPageSearch? Current { get; private set; }
    internal event Action? ProgressChanged;
    internal event Action? Completed;

    /// <summary>Replaces a search only when its workspace, revision or trimmed query changes.</summary>
    internal bool SetQuery(string? text)
    {
        if (_disposed) { return false; }
        var query = text?.Trim();
        var workspace = model.Workspace;
        if (workspace is not { InventoryReady: true } || string.IsNullOrEmpty(query))
        {
            return Clear();
        }
        if (Current is { } previous && previous.Workspace == workspace &&
            previous.Revision == workspace.ContentRevision && previous.Query == query)
        {
            return false;
        }
        Clear();
        var request = new DesktopPageSearch(workspace, query);
        Current = request;
        _active = new CancellationTokenSource();
        _ = RunAsync(request, _active);
        return true;
    }

    /// <summary>Removes ownership before cancellation can resume an old search.</summary>
    private bool Clear()
    {
        if (Current == null) { return false; }
        var active = _active;
        Current = null;
        _active = null;
        active?.Cancel();
        return true;
    }

    /// <summary>Publishes only while the same workspace, revision and request still own the results.</summary>
    private bool IsCurrent(DesktopPageSearch request) =>
        request == Current && model.Workspace == request.Workspace && request.Workspace.ContentRevision == request.Revision;

    /// <summary>Debounces typing and posts content-search progress back to the calling thread.</summary>
    private async Task RunAsync(DesktopPageSearch request, CancellationTokenSource source)
    {
        try
        {
            await Task.Delay(220, source.Token);
            var progress = new Progress<int>(processed =>
            {
                if (request.IsRunning && IsCurrent(request))
                {
                    request.Processed = processed;
                    ProgressChanged?.Invoke();
                }
            });
            var matches = await WorkspacePageSearch.FindAsync(request.Workspace, request.Query, progress, source.Token);
            if (IsCurrent(request)) { request.Matches = matches; }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception error)
        {
            DesktopLog.Error("workspace.search-failed", error);
        }
        finally
        {
            if (_active == source) { _active = null; }
            request.IsRunning = false;
            source.Dispose();
            if (IsCurrent(request)) { Completed?.Invoke(); }
        }
    }

    /// <summary>Cancels the active scan and ignores any queued progress when its window scope ends.</summary>
    public void Dispose()
    {
        _disposed = true;
        Clear();
    }
}
