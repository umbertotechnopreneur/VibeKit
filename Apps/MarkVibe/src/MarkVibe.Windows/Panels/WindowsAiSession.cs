/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; managed Windows Markdown assistant session and snapshot projection
 * Human guidance: keep the last 15 complete chat turns and show what each request includes
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.Text;
using MarkVibe.Core;

namespace MarkVibe.Windows;

/// <summary>Captures the editable document and its owning workspace model.</summary>
internal sealed record WindowsAiTarget(WorkspaceInfo Workspace, MarkdownModel Document, DocumentCatalog Catalog,
    IWorkspaceProvider Provider, AiDocumentCollection References);

/// <summary>Describes a reference using the catalog's metadata without retaining another copy of its source.</summary>
internal sealed record WindowsAiReferenceRow(string Path, string Title, int? Tokens, bool IsTarget, bool Missing);

/// <summary>Contains the conversation, active proposal, next request budget and latest reported usage.</summary>
internal sealed record WindowsAiSnapshot(string Provider, string Target, bool HasTarget, bool HasSelection, bool Busy, bool Checking,
    bool CanSend, bool CanApply, bool CanUndo, bool CanRedo, bool CanSave, string Status, string Prompt,
    string Model, string Effort, IReadOnlyList<MarkdownAiModel> Models, IReadOnlyList<WindowsAiReferenceRow> References,
    MarkdownAiResult? Result, MarkdownModel? Preview, MarkdownAiUsage Usage, MarkdownAiCapacity? Capacity,
    long TotalTokens, int RequestCount, IReadOnlyList<MarkdownAiTurn> History, string? PendingPrompt,
    MarkdownAiUsage NextUsage, MarkdownAiCapacity? NextCapacity, bool NeedsCredentials);

/// <summary>Owns the active document conversation, request preparation and explicitly accepted revisions.</summary>
internal sealed class WindowsAiSession : IDisposable
{
    /// <summary>A selected Markdown interval anchored to one parsed document revision.</summary>
    private sealed record Selection(string Fingerprint, int Start, int End, bool Unsupported);

    /// <summary>Retains one proposed source revision against the exact document sent to the provider.</summary>
    private sealed record Proposal(WindowsAiTarget Target, string Source);

    private WindowsAiTarget? _target;
    private Selection? _selection;
    private MarkdownAiResult? _result;
    private Proposal? _proposal;
    private MarkdownModel? _preview;
    private MarkdownAiTurn[] _history = [];
    private string? _pendingPrompt;
    private MarkdownAiUsage? _lastUsage;
    private MarkdownAiUsage? _contextEstimate;
    private MarkdownAiUsage? _preparedUsage;
    private string? _applyingFingerprint;
    private MarkdownAiModel[] _models = [];
    private string _provider = AiProviders.ApiKey;
    private string _status = "Check the AI connection to get started.";
    private string _prompt = "";
    private string _model = "";
    private string _effort = "medium";
    private long _totalTokens;
    private int _requestCount;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly AiConnectionService _connections;
    private readonly DesktopWorkspaceModel _workspaceModel;
    private readonly MarkdownParser _parser;
    private readonly bool _disabled;
    private bool? _needsCredentials;
    private bool _activated;
    private bool _operationSuperseded;
    private CancellationTokenSource? _connectionCheck;
    private CancellationTokenSource? _operation;

    /// <summary>Signals that the projection has changed on the owning application thread.</summary>
    public event Action? Changed;

    /// <summary>Observes the workspace from creation without reading credentials or starting a provider request.</summary>
    public WindowsAiSession(AiConnectionService connections, DesktopWorkspaceModel workspaceModel,
        DesktopOptions options, MarkdownParser parser)
    {
        _connections = connections;
        _workspaceModel = workspaceModel;
        _parser = parser;
        _disabled = options.SmokeTest;
        RefreshTarget();
        _workspaceModel.CurrentDocumentChanged += RefreshTarget;
    }

    /// <summary>Defers reading the selected provider's saved-key status until the assistant is displayed.</summary>
    private bool NeedsCredentials => _needsCredentials ??= !_disabled && _provider != AiProviders.CodexCli &&
        !_connections.ApiKeyStatus(_provider).Configured;

    /// <summary>Returns the current model settings, local context estimate and available commands.</summary>
    public WindowsAiSnapshot Snapshot()
    {
        var session = _target?.Catalog.TryGetSession(_target.Document.Path);
        var selection = _selection;
        var target = _target?.Document.Path ?? "Open a document to use Markdown AI.";
        if (selection != null)
        {
            target += selection.Unsupported ? " · Unsupported rendered selection" : " · Selected Markdown";
        }

        var references = ReferenceRows();
        var nextUsage = _preparedUsage ?? Estimate(references);
        var usage = _lastUsage ?? nextUsage;
        var hasModel = _models.Any(model => model.Id == _model);
        var capacity = hasModel ? MarkdownAi.Capacity(_model, usage) : null;
        var nextCapacity = hasModel ? MarkdownAi.Capacity(_model, nextUsage) : null;
        var busy = _operation != null;
        return new(_provider, target, _target != null, selection != null, busy, _connectionCheck != null,
            !_disabled && !NeedsCredentials && !busy && _connectionCheck == null && _target != null && hasModel &&
                !string.IsNullOrWhiteSpace(_prompt) && selection?.Unsupported != true &&
                !references.Any(reference => reference.Missing && !reference.IsTarget),
            !busy && _proposal is { } proposal && SameTarget(proposal.Target, _target),
            !busy && session?.CanUndo == true, !busy && session?.CanRedo == true,
            !busy && session?.IsModified == true, _status, _prompt, _model, _effort, _models, references, _result, _preview,
            usage, capacity, _totalTokens, _requestCount, _history, _pendingPrompt, nextUsage, nextCapacity, NeedsCredentials);
    }

    /// <summary>Updates provider and target, invalidating any operation tied to a superseded document or connection.</summary>
    public void RefreshTarget()
    {
        var provider = AiProviders.Normalize(_workspaceModel.Preferences.AiProvider);
        var workspace = _workspaceModel.Workspace;
        var target = workspace?.Document is { } document
            ? new WindowsAiTarget(workspace.Info, document, workspace.Catalog, workspace.Provider, workspace.References)
            : null;
        var providerChanged = provider != _provider;
        var documentChanged = !SameDocument(_target, target);
        var revisionChanged = !SameTarget(_target, target);
        var ownRevision = !providerChanged && !documentChanged && revisionChanged &&
            target?.Document.Fingerprint == _applyingFingerprint;
        _target = target;
        if (providerChanged || documentChanged)
        {
            ResetConversation();
            _selection = null;
            _status = "";
        }
        else if (revisionChanged)
        {
            _selection = null;
            _contextEstimate = null;
            _preview = null;
            _proposal = null;
            if (!ownRevision)
            {
                SupersedeOperation();
                _result = null;
                _status = "";
            }
        }

        if (providerChanged)
        {
            _connectionCheck?.Cancel();
            _connectionCheck = null;
            _provider = provider;
            _models = [];
            _model = "";
            _needsCredentials = null;
            _status = "Check the selected AI connection to load its models.";
        }

        Notify();
    }

    /// <summary>Accepts only offsets that refer to the current source, preserving unsupported-selection feedback.</summary>
    public void SetSelection(string fingerprint, int start, int end, bool unsupported)
    {
        var document = _target?.Document;
        if (document == null || fingerprint != document.Fingerprint)
        {
            return;
        }

        _selection = unsupported ? new(fingerprint, 0, 0, true)
            : start >= 0 && end > start && end <= document.Source.Length ? new(fingerprint, start, end, false) : null;
        _contextEstimate = null;
        Notify();
    }

    /// <summary>Clears a selection explicitly so the next request targets the full document.</summary>
    public void ClearSelection()
    {
        _selection = null;
        _contextEstimate = null;
        Notify();
    }

    /// <summary>Retains bounded prompt input in the session and refreshes its local token projection.</summary>
    public void SetPrompt(string value)
    {
        _prompt = value[..Math.Min(value.Length, MarkdownAi.PromptCharacters)];
        Notify();
    }

    /// <summary>Selects a model only from the available provider-filtered catalog.</summary>
    public void SetModel(string id)
    {
        if (_models.Any(model => model.Id == id) && _model != id)
        {
            _model = id;
            Notify();
        }
    }

    /// <summary>Applies a supported reasoning effort to the next request.</summary>
    public void SetEffort(string value)
    {
        if (MarkdownAi.Efforts.Contains(value, StringComparer.Ordinal) && _effort != value)
        {
            _effort = value;
            Notify();
        }
    }

    /// <summary>Checks local configuration and loads available models when the AI panel is explicitly used.</summary>
    public Task RefreshAvailabilityAsync(bool restart = false) => RefreshAvailabilityAsync(restart, verifiedKey: false);

    /// <summary>Starts model discovery once on first display, including a restored visible assistant.</summary>
    public Task ActivateAsync()
    {
        if (_activated)
        {
            return Task.CompletedTask;
        }
        _activated = true;
        return RefreshAvailabilityAsync();
    }

    /// <summary>Persists the verified provider before refreshing the active target and its model catalog.</summary>
    public async Task SelectVerifiedProviderAsync(string provider, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await _workspaceModel.SetPreferencesAsync(_workspaceModel.Preferences with { AiProvider = provider }, token);
        token.ThrowIfCancellationRequested();
        RefreshTarget();
        if (provider == _provider)
        {
            await RefreshAvailabilityAsync(restart: true, verifiedKey: true);
        }
    }

    /// <summary>Keeps credential setup independent of asynchronous model discovery.</summary>
    private async Task RefreshAvailabilityAsync(bool restart, bool verifiedKey)
    {
        if (_operation != null || _lifetime.IsCancellationRequested || (_connectionCheck != null && !restart))
        {
            return;
        }
        if (_disabled)
        {
            _status = "AI connections are unavailable in this application mode.";
            Notify();
            return;
        }

        var provider = _provider;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _connectionCheck?.Cancel();
        _connectionCheck = cancellation;
        if (verifiedKey)
        {
            _needsCredentials = false;
        }
        _status = "Checking AI connection…";
        Notify();
        try
        {
            var connection = await _connections.StatusAsync(provider, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            var needsCredentials = !connection.Configured;
            if (_needsCredentials != needsCredentials)
            {
                _needsCredentials = needsCredentials;
                if (needsCredentials)
                {
                    ResetConversation();
                }
                Notify();
            }
            var models = connection.Configured && connection.Available
                ? await _connections.ModelsAsync(provider, cancellation.Token) : [];
            cancellation.Token.ThrowIfCancellationRequested();
            _models = MarkdownAi.Models.Where(model => models.Contains(model.Id, StringComparer.Ordinal))
                .OrderByDescending(model => model.Id == MarkdownAi.DefaultModel).ToArray();
            _model = _models.Any(model => model.Id == _model) ? _model : _models.FirstOrDefault()?.Id ?? "";
            if (!connection.Configured || !connection.Available)
            {
                _status = connection.Message;
            }
            else if (_models.Length > 0)
            {
                _status = "AI connection ready.";
            }
            else
            {
                _status = provider == AiProviders.OpenRouter ? "No compatible OpenRouter models are available for this account."
                    : "This connection has no available models from the MarkVibe catalog.";
            }
        }
        catch (OperationCanceledException)
        {
            // A newer provider or closing window superseded this lookup.
        }
        catch (Exception error)
        {
            if (!cancellation.IsCancellationRequested)
            {
                _models = [];
                _model = "";
                var keyError = RequiresApiKey(error);
                if (!verifiedKey && keyError)
                {
                    _needsCredentials = true;
                }
                _status = verifiedKey && keyError ? "Could not load AI models." : SafeError(error, "Could not load AI models.");
            }
        }
        finally
        {
            if (ReferenceEquals(_connectionCheck, cancellation))
            {
                _connectionCheck = null;
                Notify();
            }
        }
    }

    /// <summary>Validates a batch of reference paths and commits membership only when the entire batch is readable.</summary>
    public async Task AddReferencesAsync(IReadOnlyList<string> paths)
    {
        if (_target == null || _operation != null || _lifetime.IsCancellationRequested)
        {
            return;
        }

        var target = _target;
        using var operation = BeginOperation("Checking reference documents…");
        try
        {
            var current = target.References.Paths.ToHashSet(StringComparer.Ordinal);
            var additions = paths.Select(path => WorkspacePath.Normalize(path, imported: true))
                .Distinct(StringComparer.Ordinal).Where(path => !current.Contains(path)).ToArray();
            if (current.Count + additions.Length > AiDocumentCollection.MaximumDocuments)
            {
                throw new WorkspaceException("ai-reference-limit", "Choose at most 16 reference documents.");
            }

            long bytes = 0;
            foreach (var path in current.Concat(additions))
            {
                var document = await target.Catalog.OpenAsync(target.Provider, path, operation.Token);
                bytes += Encoding.UTF8.GetByteCount(document.Source);
                if (bytes > MarkdownAi.ReferenceBytes)
                {
                    throw new WorkspaceException("ai-reference-size", "The reference collection exceeds its 4 MiB limit.");
                }
            }

            RequireCurrent(target, operation.Token);
            foreach (var path in additions)
            {
                target.References.Add(path);
            }
            _status = additions.Length > 0 ? "AI reference collection updated." : "The selected documents are already in the collection.";
        }
        catch (Exception error)
        {
            SetOperationError(target, operation, error, "Could not add these reference documents.");
        }
        finally
        {
            EndOperation(operation);
        }
    }

    /// <summary>Removes one reference, or clears the entire collection when no path is supplied.</summary>
    public void RemoveReference(string? path)
    {
        if (_target == null || _operation != null)
        {
            return;
        }

        if (path == null)
        {
            _target.References.Clear();
        }
        else
        {
            _target.References.Remove(path);
        }
        Notify();
    }

    /// <summary>Sends the active conversation in full and appends only a complete, still-current response.</summary>
    public async Task SendAsync()
    {
        if (_target == null || !Snapshot().CanSend || _lifetime.IsCancellationRequested)
        {
            return;
        }

        var target = _target;
        var provider = _provider;
        var start = _selection?.Start ?? 0;
        var end = _selection?.End ?? target.Document.Source.Length;
        var prompt = _prompt;
        var paths = target.References.Paths.Where(path => path != target.Document.Path).ToArray();
        var request = new MarkdownAiRequest(_model, _effort, prompt, target.Document.Source[start..end],
            _selection == null ? "document" : "selection", History: _history);
        _pendingPrompt = prompt;
        using var operation = BeginOperation("Checking the request context…");
        operation.CancelAfter(TimeSpan.FromSeconds(MarkdownAi.RequestTimeoutSeconds));
        var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var references = new List<MarkdownAiReference>();
            foreach (var path in paths)
            {
                var document = await target.Catalog.OpenAsync(target.Provider, path, operation.Token);
                references.Add(new(path, document.Source));
            }

            RequireCurrent(target, operation.Token);
            request = MarkdownAi.Validate(request with { References = references.ToArray() });
            var prefixes = await _connections.PrepareAsync(provider, request, operation.Token);
            RequireCurrent(target, operation.Token);
            _preparedUsage = MarkdownAi.PreparedUsage(request, prefixes);
            MarkdownAi.EnsureFits(request, prefixes);
            _status = provider switch
            {
                AiProviders.CodexCli => "Waiting for Codex CLI…",
                AiProviders.OpenRouter => "Waiting for OpenRouter…",
                _ => "Waiting for OpenAI…"
            };
            Notify();

            var exchange = await _connections.EditAsync(provider, request, prefixes, operation.Token);
            RequireCurrent(target, operation.Token);
            var result = MarkdownAi.Read(exchange, request);
            _lastUsage = result.Usage;
            if (result.Usage.Reported)
            {
                _totalTokens += result.Usage.Total;
                _requestCount++;
            }

            if (!result.Complete)
            {
                _status = result.Summary;
                return;
            }

            var original = target.Document.Source;
            var edited = result.Kind == "edit";
            var source = edited ? original[..start] + result.Markdown + original[end..] : result.Markdown;
            var preview = edited ? _parser.Parse(target.Document.Path, source) : null;
            _history = _history.Append(new MarkdownAiTurn(prompt, result.Kind, result.Markdown, result.Summary))
                .TakeLast(MarkdownAi.MaxHistoryTurns).ToArray();
            _contextEstimate = null;
            _result = result;
            _preview = preview;
            _proposal = edited && source != original ? new(target, source) : null;
            if (_prompt == prompt)
            {
                _prompt = "";
            }
            _status = "";
        }
        catch (Exception error)
        {
            var expired = System.Diagnostics.Stopwatch.GetElapsedTime(startedAt) >= TimeSpan.FromSeconds(MarkdownAi.RequestTimeoutSeconds);
            SetOperationError(target, operation, error, "The Markdown request could not be completed.", expired);
        }
        finally
        {
            _pendingPrompt = null;
            _preparedUsage = null;
            EndOperation(operation);
        }
    }

    /// <summary>Commits the staged edit only while its captured document revision is still current.</summary>
    public async Task<bool> ApplyProposalAsync(Func<CancellationToken, Task> capturePosition)
    {
        if (_proposal is not { } proposal || _operation != null || _lifetime.IsCancellationRequested)
        {
            return false;
        }

        using var operation = BeginOperation("Applying changes…");
        try
        {
            await capturePosition(operation.Token);
            RequireCurrent(proposal.Target, operation.Token);
            if (_workspaceModel.Workspace is not { } workspace || workspace.Catalog != proposal.Target.Catalog)
            {
                throw new WorkspaceException("stale-document", "The original workspace is no longer open.");
            }
            _applyingFingerprint = MarkdownParser.Fingerprint(proposal.Source);
            _workspaceModel.ApplyRevision(workspace, proposal.Target.Document, proposal.Source, DocumentRevisionAction.Edit);
            _proposal = null;
            _preview = null;
            _selection = null;
            _contextEstimate = null;
            _status = "Changes applied to the draft.";
            return true;
        }
        catch (Exception error)
        {
            SetOperationError(proposal.Target, operation, error, "Could not apply the suggested changes.");
            return false;
        }
        finally
        {
            _applyingFingerprint = null;
            EndOperation(operation);
        }
    }

    /// <summary>Discards the current proposal while retaining the completed exchange in the conversation.</summary>
    public void ClearResponse()
    {
        if (_operation != null || _result == null)
        {
            return;
        }

        _result = null;
        _preview = null;
        _proposal = null;
        _status = "";
        Notify();
    }

    /// <summary>Clears the active transcript and stops pending work from publishing into the new conversation.</summary>
    public void NewConversation()
    {
        ResetConversation();
        _status = "Conversation cleared.";
        Notify();
    }

    /// <summary>Releases locally retained turns, drafts, proposals and accounting for the active conversation.</summary>
    private void ResetConversation()
    {
        SupersedeOperation();
        _history = [];
        _prompt = "";
        _contextEstimate = null;
        _lastUsage = null;
        _result = null;
        _proposal = null;
        _preview = null;
        _totalTokens = 0;
        _requestCount = 0;
    }

    /// <summary>Stops an obsolete operation without letting its cancellation replace the newly selected state.</summary>
    private void SupersedeOperation()
    {
        if (_operation is { } operation)
        {
            _operationSuperseded = true;
            operation.Cancel();
        }
        _pendingPrompt = null;
        _preparedUsage = null;
    }

    /// <summary>Cancels the active AI request or reference validation.</summary>
    public void Cancel() => _operation?.Cancel();

    /// <summary>Projects current references without rereading or duplicating their Markdown.</summary>
    private WindowsAiReferenceRow[] ReferenceRows()
    {
        if (_target == null || _target.References.Count == 0)
        {
            return [];
        }

        var target = _target;
        var cards = target.Catalog.Cards.ToDictionary(card => card.Path, StringComparer.Ordinal);
        return target.References.Paths.Select(path => new WindowsAiReferenceRow(path,
            cards.GetValueOrDefault(path)?.Title ?? path, cards.GetValueOrDefault(path)?.Statistics?.EstimatedTokens,
            path == target.Document.Path, !cards.ContainsKey(path))).ToArray();
    }

    /// <summary>Estimates the next request using the source range and the catalog's reference token statistics.</summary>
    private MarkdownAiUsage Estimate(IReadOnlyList<WindowsAiReferenceRow> references)
    {
        var usage = _contextEstimate ??= EstimateContext();
        var promptTokens = MarkdownAi.Estimate("", _prompt).Prompt;
        var cost = references.Where(reference => !reference.IsTarget && reference.Tokens.HasValue)
            .Sum(reference => MarkdownAi.EstimateReferenceTokens(reference.Path, reference.Tokens.GetValueOrDefault()));
        var input = usage.Input - usage.Prompt + promptTokens + cost;
        return usage with { Prompt = promptTokens, Document = usage.Document + cost, Input = input, Total = input };
    }

    /// <summary>Counts the unchanged source and history once even as the user edits the prompt.</summary>
    private MarkdownAiUsage EstimateContext()
    {
        var source = _target?.Document.Source ?? "";
        if (_selection is { Unsupported: false } selection)
        {
            source = source[selection.Start..selection.End];
        }
        return MarkdownAi.Estimate(source, "", history: _history);
    }

    /// <summary>Starts an exclusive document-scoped operation with lifetime cancellation.</summary>
    private CancellationTokenSource BeginOperation(string status)
    {
        _operationSuperseded = false;
        _operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _status = status;
        Notify();
        return _operation;
    }

    /// <summary>Clears only the operation that owns the in-progress state.</summary>
    private void EndOperation(CancellationTokenSource operation)
    {
        if (ReferenceEquals(_operation, operation))
        {
            _operation = null;
            Notify();
        }
    }

    /// <summary>Rejects pending work after navigation or a revision change.</summary>
    private void RequireCurrent(WindowsAiTarget target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!SameTarget(target, _target))
        {
            throw new OperationCanceledException(token);
        }
    }

    /// <summary>Reports a fixed error or cancellation only to the workspace that initiated the operation.</summary>
    private void SetOperationError(WindowsAiTarget target, CancellationTokenSource operation, Exception error, string fallback, bool timedOut = false)
    {
        if (!_lifetime.IsCancellationRequested && !_operationSuperseded && SameTarget(target, _target) && ReferenceEquals(_operation, operation))
        {
            if (RequiresApiKey(error))
            {
                _needsCredentials = true;
            }
            _status = error is OperationCanceledException ? timedOut ? "The AI request timed out." : "AI operation cancelled."
                : SafeError(error, fallback);
        }
    }

    /// <summary>Compares active document identity across revisions while keeping workspaces isolated.</summary>
    private static bool SameDocument(WindowsAiTarget? left, WindowsAiTarget? right) => left == null || right == null
        ? left == right : ReferenceEquals(left.Catalog, right.Catalog) && left.Document.Path == right.Document.Path;

    /// <summary>Requires the exact document revision for requests, reference changes and proposed edits.</summary>
    private static bool SameTarget(WindowsAiTarget? left, WindowsAiTarget? right) => SameDocument(left, right) &&
        left?.Document.Fingerprint == right?.Document.Fingerprint;

    /// <summary>Returns to credential setup only when an API key is missing or rejected.</summary>
    private static bool RequiresApiKey(Exception error) => error is WorkspaceException
    {
        Code: "openai-key-required" or "openai-key-rejected" or "openai-key-format" or
              "openrouter-key-required" or "openrouter-key-rejected" or "openrouter-key-format"
    };

    /// <summary>Uses provider-approved errors and keeps arbitrary exception details out of the assistant panel.</summary>
    private static string SafeError(Exception error, string fallback) => error is WorkspaceException issue ? issue.Message : fallback;

    /// <summary>Publishes current state when the application still owns the session.</summary>
    private void Notify()
    {
        if (!_lifetime.IsCancellationRequested)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Cancels discovery and active requests before the window's workspace model is released.</summary>
    public void Dispose()
    {
        _workspaceModel.CurrentDocumentChanged -= RefreshTarget;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
