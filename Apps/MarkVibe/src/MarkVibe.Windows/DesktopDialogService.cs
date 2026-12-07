/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; per-window native dialog state and lifetime
 * Human guidance: retain native modal presentation with one active request per window
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
namespace MarkVibe.Windows;

/// <summary>Identifies the active desktop dialog independently of any WinUI control.</summary>
internal enum DesktopDialogKind
{
    Settings,
    ReaderAppearance,
    Paper,
    About,
    Credentials,
    Confirmation,
    UnsavedMapLayout,
    FileAssociations
}

/// <summary>Describes a modal request and its available actions using already localized text.</summary>
internal sealed record DesktopDialogRequest(DesktopDialogKind Kind, string Title, string? Message = null,
    string? PrimaryAction = null, string? SecondaryAction = null, string? CloseAction = null);

/// <summary>Serializes modal requests and owns their lifetime on one window's UI thread.</summary>
internal sealed class DesktopDialogService : IDisposable
{
    private PendingDialog? _active;
    private bool _disposed;

    /// <summary>Reports the active modal as data for the owning window.</summary>
    internal DesktopDialogRequest? ActiveRequest => _active?.Request;

    /// <summary>Indicates that a modal currently occupies the window.</summary>
    internal bool IsShowing => _active != null;

    /// <summary>Notifies window observers when a dialog acquires or releases the modal slot.</summary>
    internal event Action? Changed;

    /// <summary>Runs a native presentation sequence if no other request owns the window.</summary>
    internal async Task ShowAsync(DesktopDialogRequest request, Func<CancellationToken, Task> show,
        CancellationToken token = default)
    {
        if (_disposed || IsShowing || token.IsCancellationRequested)
        {
            return;
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending = new PendingDialog(request, lifetime);
        _active = pending;
        try
        {
            Changed?.Invoke();
            lifetime.Token.ThrowIfCancellationRequested();
            await show(lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            // The owning window or initiating command dismissed this request.
        }
        finally
        {
            _active = null;
            pending.Released.TrySetResult();
            Changed?.Invoke();
        }
    }

    /// <summary>Cancels the active modal and waits until it releases the window for a later request.</summary>
    internal Task DismissActiveAsync()
    {
        if (_active is not { } pending)
        {
            return Task.CompletedTask;
        }

        pending.Lifetime.Cancel();
        return pending.Released.Task;
    }

    /// <summary>Prevents further requests and dismisses a modal still presented by the owner.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _active?.Lifetime.Cancel();
    }

    /// <summary>Associates the current request with its cancellation and release signal.</summary>
    private sealed class PendingDialog(DesktopDialogRequest request, CancellationTokenSource lifetime)
    {
        internal DesktopDialogRequest Request { get; } = request;
        internal CancellationTokenSource Lifetime { get; } = lifetime;
        internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
