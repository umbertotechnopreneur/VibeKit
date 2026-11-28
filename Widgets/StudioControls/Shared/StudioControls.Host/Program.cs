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

internal sealed record Request(long Id, string Command, JsonElement Args);
