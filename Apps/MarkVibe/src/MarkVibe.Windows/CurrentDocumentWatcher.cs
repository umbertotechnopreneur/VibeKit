/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; current-file change notifications; 2026-10-23
 * Human guidance: Umberto Giacobbi; ask before reloading a document changed on disk
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.IO;
using System.Security.Cryptography;
using System.Text;
using MarkVibe.Core;
using Microsoft.UI.Dispatching;

namespace MarkVibe.Windows;

/// <summary>Reports one watched document's content changes without replacing its in-memory source.</summary>
internal sealed class CurrentDocumentWatcher : IDisposable
{
    private readonly DesktopWorkspaceModel _model;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _debounce;
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _lifetime;
    private string _workspaceId = "";
    private string _path = "";
    private string _fingerprint = "";
    private int _generation;
    private bool _reading;
    private bool _disposed;
    private int _retryCount;

    /// <summary>Publishes changes for the current workspace and document on the owning UI dispatcher.</summary>
    internal event Action<DocumentDiskChange>? Changed;

    /// <summary>Creates a UI-dispatched debounce boundary for background filesystem events.</summary>
    internal CurrentDocumentWatcher(DesktopWorkspaceModel model, DispatcherQueue dispatcher)
    {
        _model = model;
        _dispatcher = dispatcher;
        _debounce = dispatcher.CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(600);
        _debounce.IsRepeating = false;
        _debounce.Tick += ReadChangedFile;
        _model.CurrentDocumentChanged += WatchCurrentDocument;
    }

    /// <summary>Watches only the contained current file, including atomic replacement and later recreation.</summary>
    private void WatchCurrentDocument()
    {
        if (_disposed)
        {
            return;
        }
        Stop();
        if (_model.Workspace is not { Document: { } document } workspace)
        {
            return;
        }
        try
        {
            Start(workspace.Info.Id, document.Path, workspace.DiskFingerprint);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or WorkspaceException)
        {
            Stop();
            DesktopLog.Write("warning", "document.watch-unavailable");
        }
    }

    /// <summary>Starts observation after the previous registration and its pending reads were released.</summary>
    private void Start(string workspaceId, string path, string fingerprint)
    {
        if (!WorkspacePath.IsMarkdown(path) || fingerprint.Length != 64 || !fingerprint.All(Uri.IsHexDigit))
        {
            throw new WorkspaceException("invalid-watch", "The document watch request is invalid.");
        }

        var location = _model.Files.Resolve(workspaceId, path, allowMissingLeaf: true);
        _lifetime = new CancellationTokenSource();
        _workspaceId = workspaceId;
        _path = path;
        _fingerprint = fingerprint;
        _retryCount = 0;
        _watcher = new FileSystemWatcher(Path.GetDirectoryName(location)!, Path.GetFileName(location))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            IncludeSubdirectories = false
        };
        _watcher.Changed += FileChanged;
        _watcher.Created += FileChanged;
        _watcher.Deleted += FileChanged;
        _watcher.Renamed += FileChanged;
        _watcher.Error += WatcherError;
        _watcher.EnableRaisingEvents = true;
        // Close the read-to-registration window: a save may precede watcher setup.
        _debounce.Start();
    }

    /// <summary>Rejects queued callbacks and releases the previous file and any pending read.</summary>
    private void Stop()
    {
        _generation++;
        _debounce.Stop();
        _watcher?.Dispose();
        _watcher = null;
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
    }

    /// <summary>Returns filesystem callbacks to the owning UI thread without reading on the event thread.</summary>
    private void FileChanged(object sender, FileSystemEventArgs arguments) => QueueCheck(sender);

    /// <summary>Rechecks content after event-buffer overflow instead of trusting that every event arrived.</summary>
    private void WatcherError(object sender, ErrorEventArgs arguments) => QueueCheck(sender);

    /// <summary>Coalesces duplicate save events and rejects events belonging to a disposed watcher.</summary>
    private void QueueCheck(object sender)
    {
        if (_disposed)
        {
            return;
        }
        _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_disposed || !ReferenceEquals(sender, _watcher))
            {
                return;
            }
            _retryCount = 0;
            _debounce.Stop();
            _debounce.Start();
        });
    }

    /// <summary>Compares bounded UTF-8 content, retrying briefly while an editor is replacing or locking the file.</summary>
    private async void ReadChangedFile(DispatcherQueueTimer sender, object arguments)
    {
        _debounce.Stop();
        if (_disposed || _watcher == null || _lifetime == null)
        {
            return;
        }
        if (_reading)
        {
            _debounce.Start();
            return;
        }

        _reading = true;
        var generation = _generation;
        var cancellation = _lifetime.Token;
        byte[]? observedBytes = null;
        try
        {
            // Observation must not lock an editor out of its next save. The
            // accepted reload separately uses the provider's stable read path.
            observedBytes = await _model.Files.ReadAsync(
                _workspaceId, _path, cancellation, FileShare.ReadWrite | FileShare.Delete);
            var source = new UTF8Encoding(false, true).GetString(observedBytes);
            if (source.StartsWith('\uFEFF'))
            {
                source = source[1..];
            }
            Publish(generation, MarkdownParser.Fingerprint(source), missing: false);
        }
        catch (OperationCanceledException)
        {
            // A navigation or window close owns cancellation, not an external edit.
        }
        catch (DecoderFallbackException)
        {
            // Invalid replacement text still merits a prompt; reload validates it independently.
            var fingerprint = Convert.ToHexString(SHA256.HashData(observedBytes!)).ToLowerInvariant();
            Publish(generation, fingerprint, missing: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or WorkspaceException)
        {
            if (generation == _generation && _retryCount++ < 5)
            {
                _debounce.Start();
            }
            else
            {
                Publish(generation, "unavailable", missing: true);
            }
        }
        finally
        {
            _reading = false;
        }
    }

    /// <summary>Notifies once per observed revision and never emits a late result for another document.</summary>
    private void Publish(int generation, string fingerprint, bool missing)
    {
        if (_disposed || generation != _generation || fingerprint == _fingerprint ||
            _model.Workspace is not { Document: { } document } workspace ||
            workspace.Info.Id != _workspaceId || document.Path != _path)
        {
            return;
        }
        _fingerprint = fingerprint;
        var hasDraft = workspace.Catalog.TryGetSession(_path)?.NeedsSave == true;
        Changed?.Invoke(new(generation, document.Fingerprint, hasDraft, missing));
    }

    /// <summary>Reloads only the observed document and draft that the user approved.</summary>
    internal Task<bool> ReloadAsync(DocumentDiskChange change, CancellationToken token)
    {
        if (_disposed || change.Generation != _generation || change.Missing ||
            _model.Workspace is not { Document: { } document } workspace ||
            workspace.Info.Id != _workspaceId || document.Path != _path ||
            document.Fingerprint != change.SourceFingerprint)
        {
            return Task.FromResult(false);
        }
        return _model.ReloadAsync(token);
    }

    /// <summary>Closes the watcher and debounce timer with the desktop window.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _model.CurrentDocumentChanged -= WatchCurrentDocument;
        Stop();
        _debounce.Tick -= ReadChangedFile;
    }
}

/// <summary>Identifies an observed file revision without disclosing its contents to the UI.</summary>
internal sealed record DocumentDiskChange(int Generation, string SourceFingerprint, bool HasDraft, bool Missing);
