// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using Microsoft.UI.Dispatching;

namespace Tools.Widgets;

internal enum EffectCommand : byte { Read = 1, Enable, Disable }
public enum EffectState : byte { Unavailable, Off, On }
public readonly record struct EffectReply(bool Connected, bool Acknowledged, EffectState State);

/// <summary>Connects the launcher to the effect's own UI thread in the current Windows session.</summary>
public sealed class EffectControl : IDisposable
{
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly string Scope = GetScope();
    private readonly CancellationTokenSource stop = new();

    public EffectControl(string product, DispatcherQueue dispatcher, Func<bool> isActive, Action<bool> setActive)
    {
        var token = stop.Token;
        _ = Task.Run(() => ServeAsync(product, dispatcher, isActive, setActive, token));
    }

    private static string GetScope()
    {
        using var user = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        return $"VibeWare.Nostalgia.{user.User?.Value}.{process.SessionId}";
    }

    private static string PipeName(string product) => $"{Scope}.{product}.v1";

    public static async Task<EffectState> ReadAsync(string product, CancellationToken token)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(token);
        probe.CancelAfter(ReadTimeout);
        try { return (await ExchangeAsync(product, EffectCommand.Read, 0, probe.Token).ConfigureAwait(false)).State; }
        catch (Exception ex) when (ex is OperationCanceledException or UnauthorizedAccessException)
        {
            return EffectState.Unavailable;
        }
    }

    public static Task<EffectReply> SendCommandAsync(string product, bool enable, int connectTimeoutMs, CancellationToken token) =>
        ExchangeAsync(product, enable ? EffectCommand.Enable : EffectCommand.Disable, connectTimeoutMs, token);

    private static async Task<EffectReply> ExchangeAsync(string product, EffectCommand command, int connectTimeoutMs,
        CancellationToken token)
    {
        bool connected = false;
        using var pipe = new NamedPipeClientStream(".", PipeName(product), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(connectTimeoutMs, token).ConfigureAwait(false);
            connected = true;
            await pipe.WriteAsync(new[] { (byte)command }, token).ConfigureAwait(false);
            var response = new byte[1];
            if (await pipe.ReadAsync(response.AsMemory(), token).ConfigureAwait(false) == 1 &&
                response[0] <= (byte)EffectState.On)
                return new(true, true, (EffectState)response[0]);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException) { }
        return new(connected, false, EffectState.Unavailable);
    }

    private static async Task ServeAsync(string product, DispatcherQueue dispatcher, Func<bool> isActive,
        Action<bool> setActive, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName(product), PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var request = CancellationTokenSource.CreateLinkedTokenSource(stop);
                request.CancelAfter(TimeSpan.FromSeconds(3));
                var buffer = new byte[1];
                if (await pipe.ReadAsync(buffer.AsMemory(), request.Token).ConfigureAwait(false) != 1) continue;
                var command = (EffectCommand)buffer[0];
                if (command is not (EffectCommand.Read or EffectCommand.Enable or EffectCommand.Disable)) continue;

                request.CancelAfter(command == EffectCommand.Read ? ReadTimeout : CommandTimeout);
                // A cold start can consume most of the launcher's deadline. Drop queued changes
                // if the launcher closes its pipe before the UI thread can apply them.
                var disconnect = command == EffectCommand.Read ? Task.CompletedTask : WatchDisconnectAsync(pipe, request);
                try
                {
                    var completion = new TaskCompletionSource<EffectState>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var token = request.Token;
                    if (!dispatcher.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        try
                        {
                            if (command != EffectCommand.Read) setActive(command == EffectCommand.Enable);
                            completion.TrySetResult(isActive() ? EffectState.On : EffectState.Off);
                        }
                        catch (Exception error)
                        {
                            Serilog.Log.Warning(error, "Nostalgia control failed for {Product}", product);
                            completion.TrySetResult(EffectState.Unavailable);
                        }
                    })) return;
                    var state = await completion.Task.WaitAsync(token).ConfigureAwait(false);
                    await pipe.WriteAsync(new[] { (byte)state }, token).ConfigureAwait(false);
                }
                finally
                {
                    request.Cancel();
                    await disconnect.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException)
            {
                // A client can disconnect before reading, or another instance can be closing.
                try { await Task.Delay(100, stop).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            catch (UnauthorizedAccessException) { return; }
        }
    }

    private static async Task WatchDisconnectAsync(NamedPipeServerStream pipe, CancellationTokenSource request)
    {
        try { await pipe.ReadAsync(new byte[1], request.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        catch (IOException) { }
        request.Cancel();
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}
