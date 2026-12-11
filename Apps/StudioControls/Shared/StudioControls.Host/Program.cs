using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Host;

// The private pipes belong to one GTK process. EOF cancels outstanding work and never issues an OBS mutation.
internal static class Program
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static async Task Main(string[] args)
    {
        if (args.FirstOrDefault() == "--subtitle-ollama")
        {
            Environment.ExitCode = await SubtitleCommand.RunAsync(args);
            return;
        }
        if (args is ["--log-stdin", var file] && Path.IsPathFullyQualified(file))
        {
            StudioLog.Open(file);
            try
            {
                while (await Console.In.ReadLineAsync() is { } record)
                {
                    if (record.Length > 4096) continue;
                    try
                    {
                        var entry = JsonSerializer.Deserialize<NativeLog>(record, Json);
                        if (entry is { Source.Length: <= 160, Operation.Length: <= 160 })
                            StudioLog.Native(entry.Level, entry.Source, entry.Operation, entry.ErrorType, entry.ElapsedMs);
                    }
                    catch (JsonException) { }
                }
            }
            finally { StudioLog.Close(); }
            return;
        }
        if (args is not ["--synthetic"] && Environment.GetEnvironmentVariable("STUDIO_LOG_DIRECTORY") is { } directory &&
            Path.IsPathFullyQualified(directory))
            StudioLog.Open(Path.Combine(directory, "host.log"));
        StudioLog.Event("host", "startup");
        try { await RunAsync(args); }
        catch (Exception error) { StudioLog.Event("host", "ipc", "failed", error); throw; }
        finally { StudioLog.Event("host", "shutdown"); StudioLog.Close(); }
    }

    private static async Task RunAsync(string[] args)
    {
        using var lifetime = new CancellationTokenSource();
        using var output = new SemaphoreSlim(1);
        await using var session = new Session(args is ["--synthetic"]);
        var requests = new ConcurrentDictionary<long, CancellationTokenSource>();
        List<Task> pending = [];
        try
        {
            while (await Console.In.ReadLineAsync() is { } line)
            {
                var request = JsonSerializer.Deserialize<Request>(line, Json)
                    ?? throw new InvalidDataException("Missing bridge request.");
                if (request.Command == "cancel")
                {
                    lock (requests)
                        if (requests.TryGetValue(request.Id, out var cancel)) cancel.Cancel();
                    continue;
                }
                var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                if (!requests.TryAdd(request.Id, source)) throw new InvalidDataException("Duplicate request.");
                pending.RemoveAll(t => t.IsCompletedSuccessfully);
                pending.Add(Reply(request, source));
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            await Task.WhenAll(pending);
        }

        async Task Reply(Request request, CancellationTokenSource source)
        {
            string response;
            try
            {
                var value = await session.ExecuteAsync(request, source.Token);
                response = JsonSerializer.Serialize(new { request.Id, value, presentation = session.Presentation(request.Command) }, Json);
            }
            catch (Exception e)
            {
                if (request.Command is "connect" or "stop" or "start" or "pause" or "scene" or "preflight" or "workflowSwitch"
                    or "librarySave" or "saveTimer" or "savePreset" or "applyProject")
                    StudioLog.Event("host", request.Command, "failed", e);
                response = JsonSerializer.Serialize(new { request.Id,
                    error = e.GetType().Name, message = e.Message,
                    missingScene = (e as MissingSceneException)?.Scene, stepIndex = (e as MissingSceneException)?.StepIndex,
                    requestSent = e is ObsConnectionException { RequestSent: true },
                    liveSnapshot = session.Snapshot(), presentation = session.Presentation(request.Command) }, Json);
            }
            finally { lock (requests) requests.TryRemove(request.Id, out _); }
            await output.WaitAsync();
            try { await Console.Out.WriteLineAsync(response); await Console.Out.FlushAsync(); }
            finally { output.Release(); source.Dispose(); }
        }
    }
}

internal sealed record NativeLog(string Level, string Source, string Operation, string? ErrorType, double? ElapsedMs);

internal sealed record Request(long Id, string Command, JsonElement Args);
