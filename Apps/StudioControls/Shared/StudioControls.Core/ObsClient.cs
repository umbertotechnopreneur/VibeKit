using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VibeKit.StudioControls.Core;

public interface IObsClient
{
    long ConnectionGeneration { get; }
    long RecordingEpoch => 0;
    long SplitEpoch => 0;
    string? RecordingStartPath => null;
    Task<JsonElement> CallAsync(string requestType, object? data = null, CancellationToken cancellationToken = default);
}

/// <summary>A transport owns exactly one websocket; implementations must honor cancellation.</summary>
public interface IObsTransport : IAsyncDisposable
{
    Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken);
    Task SendAsync(string message, CancellationToken cancellationToken);
    Task<string> ReceiveAsync(CancellationToken cancellationToken);
    Task CloseAsync(CancellationToken cancellationToken);
    void Abort();
}

public sealed class WebSocketObsTransport : IObsTransport
{
    private const int MaximumMessageBytes = 1024 * 1024;
    private readonly ClientWebSocket socket = new();

    public WebSocketObsTransport()
    {
        // This connection is local; system HTTP proxies must never receive the OBS password.
        socket.Options.Proxy = null;
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
    }

    public Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken) => socket.ConnectAsync(endpoint, cancellationToken);

    public async Task SendAsync(string message, CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(message);
        await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> ReceiveAsync(CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[8192];
        using var message = new MemoryStream();
        ValueWebSocketReceiveResult part;
        do
        {
            part = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            // obs-websocket v5 closes with 4009 when Identify is rejected. The close
            // reason is server-controlled and must never be copied into diagnostics.
            if (part.MessageType == WebSocketMessageType.Close && (int?)socket.CloseStatus == 4009)
                throw new AuthenticationException("OBS rejected authentication.");
            if (part.MessageType != WebSocketMessageType.Text)
                throw new InvalidDataException("OBS closed the connection or sent a non-text message.");
            if (message.Length + part.Count > MaximumMessageBytes)
                throw new InvalidDataException("The OBS message exceeded the size limit.");
            message.Write(buffer, 0, part.Count);
        } while (!part.EndOfMessage);
        return new UTF8Encoding(false, true).GetString(message.GetBuffer(), 0, checked((int)message.Length));
    }

    public Task CloseAsync(CancellationToken cancellationToken) => socket.State is WebSocketState.Open or WebSocketState.CloseReceived
        ? socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Controller closed", cancellationToken)
        : Task.CompletedTask;

    public void Abort() => socket.Abort();
    public ValueTask DisposeAsync()
    {
        socket.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>OBS websocket v5 RPC with one absolute deadline, serialized requests and no replay.</summary>
public sealed class ObsClient : IObsClient, IAsyncDisposable
{
    private readonly ObsConnectionSettings settings;
    private readonly Func<IObsTransport> transportFactory;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly TimeSpan requestTimeout;
    private readonly Action<string>? reportCleanupFailure;
    private IObsTransport? transport;
    private long connectionGeneration;
    private long recordingEpoch, splitEpoch;
    private volatile string? recordingStartPath;
    public string? RecordingStartPath => recordingStartPath;
    public long RecordingEpoch => Interlocked.Read(ref recordingEpoch);
    public long SplitEpoch => Interlocked.Read(ref splitEpoch);
    public long ConnectionGeneration => Interlocked.Read(ref connectionGeneration);
    internal MicrophoneMeter? MicrophoneMeter { get; }
    private bool identified;
    private string? handshakeStage;
    private volatile bool disposed;

    public ObsClient(ObsConnectionSettings settings, Func<IObsTransport>? transportFactory = null, TimeSpan? requestTimeout = null, Action<string>? reportCleanupFailure = null)
    {
        settings.Validate();
        this.settings = settings;
        this.reportCleanupFailure = reportCleanupFailure;
        this.transportFactory = transportFactory ?? (() => new WebSocketObsTransport());
        // Custom transports stay completely isolated from real OBS.
        if (transportFactory is null) MicrophoneMeter = new(settings, this.transportFactory);
        this.requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(3);
        if (this.requestTimeout <= TimeSpan.Zero || this.requestTimeout > TimeSpan.FromSeconds(30))
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));
    }

    public Task ConnectAsync(CancellationToken cancellationToken = default, TimeSpan? timeout = null) => ExecuteAsync<object?>(async token =>
    {
        await EnsureConnectedAsync(token).ConfigureAwait(false);
        return null;
    }, "Connect", cancellationToken, timeout);

    public Task<JsonElement> CallAsync(string requestType, object? data = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestType);
        return ExecuteAsync(async token =>
        {
            await EnsureConnectedAsync(token).ConfigureAwait(false);
            string requestId = Guid.NewGuid().ToString();
            string message = JsonSerializer.Serialize(new
            {
                op = 6,
                d = new { requestType, requestId, requestData = data ?? new { } }
            });
            // Mark before sending: even a partial send can execute a mutation remotely.
            bool requestSent = true;
            try
            {
                await transport!.SendAsync(message, token).ConfigureAwait(false);
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    using JsonDocument document = JsonDocument.Parse(await transport.ReceiveAsync(token).ConfigureAwait(false));
                    JsonElement root = document.RootElement;
                    int opcode = root.GetProperty("op").GetInt32();
                    if (opcode == 5 && root.TryGetProperty("d", out var eventData))
                    {
                        string type = JsonRead.String(eventData, "eventType");
                        if (type == "RecordFileChanged") Interlocked.Increment(ref splitEpoch);
                        if (type == "RecordStateChanged" && eventData.TryGetProperty("eventData", out var state)
                            && JsonRead.String(state, "outputState") == "OBS_WEBSOCKET_OUTPUT_STARTED")
                        {
                            Interlocked.Increment(ref recordingEpoch);
                            Interlocked.Exchange(ref splitEpoch, 0);
                            recordingStartPath = JsonRead.String(state, "outputPath");
                        }
                    }
                    if (opcode != 7) continue;
                    JsonElement result = root.GetProperty("d");
                    if (result.GetProperty("requestId").GetString() != requestId) continue;
                    JsonElement status = result.GetProperty("requestStatus");
                    if (!status.GetProperty("result").GetBoolean())
                    {
                        int? code = status.TryGetProperty("code", out JsonElement value) ? value.GetInt32() : null;
                        // Do not copy an arbitrary server comment or payload into diagnostics.
                        throw new ObsRequestException(requestType, code);
                    }
                    if (!result.TryGetProperty("responseData", out JsonElement response))
                        return JsonSerializer.SerializeToElement(new { });
                    if (response.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid OBS response data.");
                    return response.Clone();
                }
            }
            catch (ObsRequestException) { throw; }
            catch (Exception exception) when (IsConnectionFailure(exception))
            {
                throw new ObsConnectionException($"OBS did not confirm {requestType}; its outcome may be uncertain.", requestSent, exception);
            }
        }, requestType, cancellationToken);
    }

    private async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, string operationName, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        long started = Stopwatch.GetTimestamp();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? requestTimeout);
        // A cancelled waiter must not abort the socket belonging to the active operation.
        await gate.WaitAsync(deadline.Token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var result = await operation(deadline.Token).ConfigureAwait(false);
            if (!operationName.StartsWith("Get", StringComparison.Ordinal))
                StudioLog.Event("obs", operationName, "confirmed", elapsedMs: Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return result;
        }
        catch (ObsRequestException error)
        {
            StudioLog.Event("obs", operationName, "rejected", error, Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                debug: operationName.StartsWith("Get", StringComparison.Ordinal));
            throw;
        }
        catch (Exception exception) when (IsConnectionFailure(exception))
        {
            StudioLog.Event("obs", handshakeStage ?? operationName, deadline.IsCancellationRequested
                ? cancellationToken.IsCancellationRequested ? "cancelled" : "timeout"
                : exception is ObsConnectionException { RequestSent: true } ? "uncertain" : "connection-lost",
                exception, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            handshakeStage = null;
            await DiscardTransportAsync().ConfigureAwait(false);
            if (exception is ObsConnectionException) throw;
            throw new ObsConnectionException($"Could not complete OBS {operationName}.", false, exception);
        }
        finally { gate.Release(); }
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (identified) return;
        recordingStartPath = null;
        handshakeStage = "handshake.socket";
        transport = transportFactory();
        await transport.ConnectAsync(settings.Endpoint, cancellationToken).ConfigureAwait(false);
        await IdentifyAsync(transport, settings, 1 << 6, cancellationToken, value => handshakeStage = value).ConfigureAwait(false);
        Interlocked.Increment(ref connectionGeneration);
        identified = true;
        handshakeStage = null;
    }

    internal static async Task IdentifyAsync(IObsTransport transport, ObsConnectionSettings settings,
        int subscriptions, CancellationToken cancellationToken, Action<string>? stage = null)
    {
        stage?.Invoke("handshake.hello");
        using JsonDocument hello = JsonDocument.Parse(await transport.ReceiveAsync(cancellationToken).ConfigureAwait(false));
        if (hello.RootElement.GetProperty("op").GetInt32() != 0)
            throw new InvalidDataException("OBS did not send a websocket v5 greeting.");
        JsonElement greeting = hello.RootElement.GetProperty("d");
        var identify = new Dictionary<string, object> { ["rpcVersion"] = 1, ["eventSubscriptions"] = subscriptions };
        if (greeting.TryGetProperty("authentication", out JsonElement authentication))
        {
            if (string.IsNullOrEmpty(settings.Password))
                throw new AuthenticationException("OBS requires authentication.");
            string salt = authentication.GetProperty("salt").GetString() ?? throw new InvalidDataException("Missing OBS salt.");
            string challenge = authentication.GetProperty("challenge").GetString() ?? throw new InvalidDataException("Missing OBS challenge.");
            string secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(settings.Password + salt)));
            identify["authentication"] = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
        }
        stage?.Invoke("handshake.identify");
        await transport.SendAsync(JsonSerializer.Serialize(new { op = 1, d = identify }), cancellationToken).ConfigureAwait(false);
        using JsonDocument response = JsonDocument.Parse(await transport.ReceiveAsync(cancellationToken).ConfigureAwait(false));
        if (response.RootElement.GetProperty("op").GetInt32() != 2)
            throw new InvalidDataException("OBS did not accept authentication.");
    }

    private static bool IsConnectionFailure(Exception exception) => exception is ObsConnectionException or
        WebSocketException or AuthenticationException or IOException or InvalidDataException or OperationCanceledException or JsonException or
        InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or
        DecoderFallbackException or TimeoutException;

    private async Task DiscardTransportAsync()
    {
        // Invalidate pinned workflow sessions before any cleanup can issue another request.
        if (identified) Interlocked.Increment(ref connectionGeneration);
        identified = false;
        MicrophoneMeter?.SetActive(false);
        IObsTransport? previous = transport;
        transport = null;
        if (previous is null) return;
        AbortTransport(previous);
        try { await previous.DisposeAsync().ConfigureAwait(false); }
        catch (Exception error) when (IsConnectionFailure(error))
        { reportCleanupFailure?.Invoke("obs.cleanup.dispose." + error.GetType().Name); }
    }

    private void AbortTransport(IObsTransport connection)
    {
        try { connection.Abort(); }
        catch (Exception error) when (IsConnectionFailure(error))
        { reportCleanupFailure?.Invoke("obs.cleanup.abort." + error.GetType().Name); }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(requestTimeout);
        await gate.WaitAsync(deadline.Token).ConfigureAwait(false);
        try
        {
            if (transport is not null)
            {
                try { await transport.CloseAsync(deadline.Token).ConfigureAwait(false); }
                catch (Exception exception) when (IsConnectionFailure(exception)) { /* Close is best effort. */ }
                await DiscardTransportAsync().ConfigureAwait(false);
            }
        }
        finally { gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        if (MicrophoneMeter is not null) await MicrophoneMeter.DisposeAsync().ConfigureAwait(false);
        if (transport is { } active) AbortTransport(active);
        await gate.WaitAsync().ConfigureAwait(false);
        try { await DiscardTransportAsync().ConfigureAwait(false); }
        finally { gate.Release(); }
    }
}
