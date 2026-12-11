using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text.Json;

namespace VibeKit.StudioControls.Core;

// OBS reports a multiplier for each channel every 50 ms. Track the largest post-fader
// peak so stereo inputs with a quiet left channel still warn on a loud right channel.
internal sealed class MicrophoneReading(TimeProvider clock)
{
    private long? sample, quietSince, clippedAt;
    private static readonly TimeSpan Stale = TimeSpan.FromSeconds(1);

    public void Reset() => (sample, quietSince, clippedAt) = (null, null, null);

    public void Observe(JsonElement packet, string source = MicrophoneMeter.InputName)
    {
        if (!packet.TryGetProperty("op", out var op) || !op.TryGetInt32(out var opcode) || opcode != 5 ||
            !packet.TryGetProperty("d", out var data) || !data.TryGetProperty("eventType", out var type) ||
            type.GetString() != "InputVolumeMeters" || !data.TryGetProperty("eventData", out var eventData) ||
            !eventData.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Array) return;

        foreach (var input in inputs.EnumerateArray())
        {
            if (!input.TryGetProperty("inputName", out var name) || name.GetString() != source ||
                !input.TryGetProperty("inputLevelsMul", out var channels) || channels.ValueKind != JsonValueKind.Array) continue;
            double peak = -1;
            foreach (var channel in channels.EnumerateArray())
                if (channel.ValueKind == JsonValueKind.Array && channel.GetArrayLength() >= 2 &&
                    channel[1].ValueKind == JsonValueKind.Number && channel[1].TryGetDouble(out double value) &&
                    double.IsFinite(value) && value >= 0)
                    peak = Math.Max(peak, value);
            if (peak < 0) break;
            long now = clock.GetTimestamp();
            if (sample is { } previous && clock.GetElapsedTime(previous, now) >= Stale) Reset();
            sample = now;
            // Continuous signal below -40 dBFS; full-scale peaks are held for readability.
            quietSince = peak < 0.01 ? quietSince ?? now : null;
            if (peak >= 1.0) clippedAt = now;
            return;
        }
        Reset();
    }

    public string Status => sample is not { } updated || clock.GetElapsedTime(updated) >= Stale ? "unknown"
        : clippedAt is { } clipped && clock.GetElapsedTime(clipped) < TimeSpan.FromSeconds(2) ? "clip"
        : quietSince is { } quiet && clock.GetElapsedTime(quiet) >= TimeSpan.FromSeconds(3) ? "low" : "ok";
}

// The high-rate stream has its own read-only connection. It cannot queue events ahead of StopRecord.
internal sealed class MicrophoneMeter(ObsConnectionSettings settings, Func<IObsTransport> factory) : IAsyncDisposable
{
    internal const string InputName = "Mic/Aux";
    private readonly object gate = new();
    private readonly MicrophoneReading reading = new(TimeProvider.System);
    private CancellationTokenSource? active;
    private long? failedAt;
    private string sourceName = InputName;
    private bool disposed;
    private Task workers = Task.CompletedTask;

    public string Status { get { lock (gate) return reading.Status; } }

    public void SetActive(bool enabled, string source = InputName)
    {
        lock (gate)
        {
            if (disposed) return;
            if (!enabled || sourceName != source)
            {
                active?.Cancel();
                active = null;
                failedAt = null;
                reading.Reset();
                sourceName = source;
                if (!enabled) return;
            }
            if (active is not null || failedAt is { } failed && Stopwatch.GetElapsedTime(failed) < TimeSpan.FromSeconds(10)) return;
            var run = new CancellationTokenSource();
            active = run;
            var next = Task.Run(() => ListenAsync(run, source));
            workers = workers.IsCompleted ? next : Task.WhenAll(workers, next);
        }
    }

    private async Task ListenAsync(CancellationTokenSource run, string source)
    {
        try
        {
            await using var socket = factory();
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(run.Token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(3));
                await socket.ConnectAsync(settings.Endpoint, deadline.Token).ConfigureAwait(false);
                await ObsClient.IdentifyAsync(socket, settings, 1 << 16, deadline.Token).ConfigureAwait(false);
            }
            while (!run.IsCancellationRequested)
            {
                using var packet = JsonDocument.Parse(await socket.ReceiveAsync(run.Token).ConfigureAwait(false));
                lock (gate)
                    if (ReferenceEquals(run, active)) reading.Observe(packet.RootElement, source);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or WebSocketException
            or AuthenticationException or OperationCanceledException or InvalidOperationException or KeyNotFoundException
            or FormatException or ArgumentException or TimeoutException or OverflowException)
        { /* Meter availability never changes the control socket or an active take. */ }
        finally
        {
            lock (gate)
            {
                if (ReferenceEquals(run, active))
                {
                    active = null;
                    failedAt = Stopwatch.GetTimestamp();
                    reading.Reset();
                }
                run.Dispose();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task stopped;
        lock (gate)
        {
            SetActive(false);
            disposed = true;
            stopped = workers;
        }
        await stopped.ConfigureAwait(false);
    }
}

public sealed partial class StudioService
{
    private async Task<JsonElement> ReadSpecialAudioInputsAsync(CancellationToken token)
    {
        try { return await CallAsync("GetSpecialInputs", null, token).ConfigureAwait(false); }
        catch (ObsRequestException) { return default; }
    }

    private static string RoutedInputName(string name, JsonElement routing)
    {
        string? slot = name switch { MicrophoneMeter.InputName => "mic1", "Desktop Audio" => "desktop1", _ => null };
        return slot is not null && routing.ValueKind == JsonValueKind.Object &&
            JsonRead.String(routing, slot) is { Length: > 0 } source ? source : name;
    }

    public string? GetMicrophoneLevel(StudioStatus? status)
    {
        if (status is not { ConnectionAvailable: true, IsFresh: true, IsRecording: true, IsPaused: false }) return null;
        if (!status.AudioAvailable.GetValueOrDefault(MicrophoneMeter.InputName) ||
            !status.AudioMutes.TryGetValue(MicrophoneMeter.InputName, out bool muted)) return "unknown";
        return muted ? "muted" : (client as ObsClient)?.MicrophoneMeter?.Status ?? "unknown";
    }
}
