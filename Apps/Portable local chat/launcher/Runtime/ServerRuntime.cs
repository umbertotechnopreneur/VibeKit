using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortableLocalChat;

internal enum ServerState { Stopped, Starting, Ready, Failed, Unmanaged }

internal sealed record ServerStatus(
    ServerState State, int Port, string Model, int? ProcessId, string ModelAlias, string? Detail = null)
{
    public bool Running => ProcessId.HasValue;
    public bool Ready => State == ServerState.Ready;
}

internal sealed class ServerRuntime(LauncherContext context)
{
    private const int AdaptiveChatIdleSeconds = 45;
    private static readonly HttpClient HealthClient = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromMilliseconds(700),
        MaxResponseContentBufferSize = 4096
    };

    private readonly string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.Root));
    private readonly ServerCompanions companions = new(context);

    public string? LastWarning { get; private set; }

    private string SessionPath => Path.Combine(root, "logs", "console-session.json");

    public async Task<ServerStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var settings = context.LoadSettings();
        var session = ReadSession();
        var owned = FindOwnedServers();
        if (session is not null && owned.Exists(process => MatchesSession(process, session)))
        {
            var (state, detail) = await ProbeHealthAsync(session, cancellationToken);
            using var process = FindProcess(session.ProcessId);
            if (process is null || !TryReadIdentity(process, out var identity) || !MatchesSession(identity, session))
                return Failed(session);
            return new(state, session.Port, session.Model, session.ProcessId, session.ModelAlias, detail);
        }

        if (owned.Count > 0)
            return new(ServerState.Unmanaged, settings.Port, "", owned[0].Id, settings.ModelAlias,
                "A process from this kit is running without a matching session. Stop it or restart the server.");
        return session is null
            ? new(ServerState.Stopped, settings.Port, settings.SelectedModel, null, settings.ModelAlias)
            : Failed(session);
    }

    private static ServerStatus Failed(ServerSession session) =>
        new(ServerState.Failed, session.Port, session.Model, null, session.ModelAlias,
            "The chat server exited. Open Diagnostics to see its log.");

    private static async Task<(ServerState State, string? Detail)> ProbeHealthAsync(
        ServerSession session, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await HealthClient.GetAsync($"http://127.0.0.1:{session.Port}/health", cancellationToken);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var json = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
                if (json.RootElement.ValueKind == JsonValueKind.Object &&
                    json.RootElement.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String &&
                    status.GetString() == "ok")
                    return (ServerState.Ready, null);
                return (ServerState.Failed, "The local server returned an unrecognized health response.");
            }

            if (response.StatusCode != HttpStatusCode.ServiceUnavailable)
                return (ServerState.Failed, $"The local server health endpoint returned HTTP {(int)response.StatusCode}.");
        }
        catch (JsonException)
        {
            return (ServerState.Failed, "The local server returned an unreadable health response.");
        }
        catch (HttpRequestException) when (!cancellationToken.IsCancellationRequested) { }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }

        return (ServerState.Starting, "Waiting for the local model. Refresh status to see when it is ready.");
    }

    public Task StartAsync(CancellationToken cancellationToken = default) =>
        RunExclusive(() => StartCore(PrepareStart(), cancellationToken), cancellationToken);

    public Task EnsureStartedAsync(CancellationToken cancellationToken) =>
        RunExclusive(() =>
        {
            var owned = FindOwnedServers();
            var session = ReadSession();
            if (owned.Count == 0)
                StartCore(PrepareStart(), cancellationToken);
            else if (session is null || !owned.Exists(process => MatchesSession(process, session)))
                throw new InvalidOperationException("A server from this kit is already running without a matching session. Use the launcher to inspect it.");
        }, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken = default) =>
        RunExclusive(() => StopCore(cancellationToken), cancellationToken);

    public async Task<T> WhileStoppedAsync<T>(Func<T> operation, CancellationToken cancellationToken)
    {
        T result = default!;
        await RunExclusive(() =>
        {
            if (FindOwnedServers().Count != 0)
                throw new InvalidOperationException("Stop this kit's server before deleting model files.");
            result = operation();
        }, cancellationToken);
        return result;
    }

    public Task RestartAsync(CancellationToken cancellationToken = default) =>
        RunExclusive(() =>
        {
            // Validate the new profile before stopping the current session.
            var start = PrepareStart();
            var active = ReadSession();
            if (active is not null && active.Port != start.Settings.Port &&
                FindOwnedServers().Exists(process => MatchesSession(process, active)))
                EnsurePortAvailable(start.Settings.Port);
            StopCore(cancellationToken);
            StartCore(start, cancellationToken);
        }, cancellationToken);

    private Task RunExclusive(Action operation, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("This portable runtime requires Windows.");
            var identifier = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
            using var gate = new Mutex(false, @"Local\PortableLocalChat-" + identifier);
            try
            {
                if (!gate.WaitOne(TimeSpan.FromSeconds(3)))
                    throw new InvalidOperationException("Another launcher is changing this server. Try again once it finishes.");
            }
            catch (AbandonedMutexException)
            {
                // The predecessor exited. The operation still checks the live processes.
            }
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                LastWarning = null;
                operation();
            }
            finally { gate.ReleaseMutex(); }
        }, cancellationToken);

    private StartProfile PrepareStart()
    {
        var settings = context.LoadSettings();
        if (string.IsNullOrWhiteSpace(settings.SelectedModel))
            throw new InvalidOperationException("Choose a GGUF in Models before starting the chat.");

        var model = ResolveGguf(settings.SelectedModel, "model");
        if (Path.GetFileName(model).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a model in Models. A vision projector is a separate file.");
        CheckModelShards(model);

        string? projector = null;
        if (!string.IsNullOrWhiteSpace(settings.SelectedProjector))
        {
            projector = ResolveGguf(settings.SelectedProjector, "projector");
            if (PathEquals(model, projector))
                throw new InvalidOperationException("Choose a GGUF projector different from the model file.");
        }

        var backend = settings.RuntimeBackend.ToLowerInvariant();
        var engine = Path.Combine(SetupInventory.RuntimeDirectory(root, backend), "llama-server.exe");
        if (!File.Exists(engine))
            throw new FileNotFoundException($"Install the {backend.ToUpperInvariant()} runtime in Setup.", engine);
        var documentFolder = companions.ResolveDocumentFolder(settings.DocumentsFolder);
        return new(settings, backend, engine, model, projector, documentFolder);
    }

    private void StartCore(StartProfile profile, CancellationToken cancellationToken)
    {
        if (FindOwnedServers().Count != 0)
            throw new InvalidOperationException("A server is already running for this folder. Choose Restart to apply changes.");
        var settings = profile.Settings;
        var port = settings.Port.ToString(CultureInfo.InvariantCulture);
        EnsurePortAvailable(settings.Port);

        var logFolder = Path.Combine(root, "logs");
        Directory.CreateDirectory(logFolder);
        var logPrefix = "server-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var logPath = Path.Combine(logFolder, logPrefix + ".log");
        var info = new ProcessStartInfo(profile.Executable)
        {
            WorkingDirectory = Path.GetDirectoryName(profile.Executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        AddArguments(info, "--model", profile.Model, "--host", "127.0.0.1", "--port", port,
            "--alias", settings.ModelAlias, "--ctx-size", settings.ContextSize.ToString(CultureInfo.InvariantCulture),
            "--n-gpu-layers", profile.Backend == "cpu" ? "0" : settings.GpuLayers,
            "--parallel", "1", "--batch-size", "256", "--ubatch-size", "128",
            "--flash-attn", "auto", "--cache-type-k", settings.CacheType, "--cache-type-v", settings.CacheType,
            "--jinja", "--log-file", logPath);
        if (profile.Backend == "cpu") AddArguments(info, "--device", "none");
        if (settings.AdaptiveModelMemory)
            AddAdaptiveMemoryArguments(info, profile, cancellationToken);
        if (profile.Projector is not null) AddArguments(info, "--mmproj", profile.Projector);
        if (profile.DocumentFolder is not null)
            AddArguments(info, "--mcp-servers-config", companions.WriteDocumentConfig(profile.DocumentFolder));
        var webUi = Path.Combine(root, "artifacts", "web-ui");
        if (File.Exists(Path.Combine(webUi, "index.html")))
        {
            var backendConfiguration = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["portableChatBackend.runtime"] = profile.Backend.ToUpperInvariant(),
                ["portableChatBackend.gpuLayers"] = profile.Backend == "cpu" ? "0" : settings.GpuLayers,
                ["portableChatBackend.cacheType"] = settings.CacheType,
                ["portableChatBackend.modelMemory"] = settings.AdaptiveModelMemory ? "Adaptive" : "Keep chat loaded"
            });
            AddArguments(info, "--path", webUi, "--ui-config", backendConfiguration);
        }
        SetProcessEnvironment(info);

        cancellationToken.ThrowIfCancellationRequested();
        using var server = Process.Start(info) ?? throw new InvalidOperationException("Windows did not start the chat server.");
        var recorded = false;
        try
        {
            var session = new ServerSession(server.Id, server.StartTime.ToUniversalTime(), context.ToKitPath(profile.Model),
                settings.Port, settings.ModelAlias, settings.AdaptiveModelMemory ? AdaptiveChatIdleSeconds : 0);
            WriteSession(session);
            recorded = true;
        }
        finally
        {
            // If there is no session to return to, stop only the child we just launched.
            if (!recorded && !server.HasExited)
            {
                server.Kill();
                server.WaitForExit(5000);
            }
        }
        if (server.HasExited)
            throw new InvalidOperationException($"The server exited with code {server.ExitCode}. Check {logPrefix}.log in Diagnostics.");
        if (settings.CreativeEnabled)
            LastWarning = companions.TryStartCreative(settings, profile.Backend, server, cancellationToken);
    }

    private static void AddAdaptiveMemoryArguments(
        ProcessStartInfo start, StartProfile profile, CancellationToken cancellationToken)
    {
        var totalRam = WindowsMemoryHeadroom.Read()?.TotalMiB;
        int promptCacheMiB = totalRam switch
        {
            >= 49_152 => 2048,
            >= 24_576 => 1024,
            >= 12_288 => 512,
            _ => 256
        };
        // llama.cpp unloads its model, active KV and vision projector on idle
        // and reloads them on demand. Its separate host prompt cache has its own cap.
        AddArguments(start, "--sleep-idle-seconds", AdaptiveChatIdleSeconds.ToString(CultureInfo.InvariantCulture), "--cache-ram",
            promptCacheMiB.ToString(CultureInfo.InvariantCulture));
        if (profile.Backend != "cuda" || !profile.Settings.CreativeEnabled ||
            profile.Settings.GpuLayers != "auto") return;

        var gpu = ImageMemoryBudget.ReadGpuAsync(cancellationToken).GetAwaiter().GetResult();
        int margin = gpu?.FreeMiB switch
        {
            >= 12_288 => 4096,
            >= 8192 => 3072,
            >= 5120 => 2048,
            _ => 1024
        };
        AddArguments(start, "--fit-target", margin.ToString(CultureInfo.InvariantCulture));
    }

    private static void EnsurePortAvailable(int port)
    {
        using var listener = new TcpListener(IPAddress.Loopback, port);
        try { listener.Start(); }
        catch (SocketException ex)
        {
            throw new InvalidOperationException($"Another process is listening on port {port}.", ex);
        }
    }

    private void StopCore(CancellationToken cancellationToken)
    {
        var owned = FindOwnedServers();
        companions.StopCreative(cancellationToken);
        foreach (var identity in owned)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var process = FindProcess(identity.Id);
            if (process is null || !TryReadIdentity(process, out var current)) continue;
            if (current.StartedUtc != identity.StartedUtc || !PathEquals(current.Executable, identity.Executable))
                throw new InvalidOperationException("The server process changed. Refresh the launcher before stopping it.");
            try
            {
                process.Kill();
                if (!process.WaitForExit(5000))
                    throw new InvalidOperationException($"Server {identity.Id} is still stopping. Keep the kit connected.");
            }
            catch (InvalidOperationException) when (process.HasExited) { }
        }
        if (FindOwnedServers().Count != 0)
            throw new InvalidOperationException("A chat server from this kit is still stopping. Keep the kit connected.");
        if (File.Exists(SessionPath))
            File.Delete(SessionPath);
    }

    private List<ProcessIdentity> FindOwnedServers()
    {
        var cpu = Path.Combine(root, "runtime", "cpu", "llama-server.exe");
        var cuda = Path.Combine(root, "runtime", "llama-server.exe");
        var processes = new List<ProcessIdentity>();
        foreach (var process in Process.GetProcessesByName("llama-server"))
        {
            using (process)
            {
                if (TryReadIdentity(process, out var identity) &&
                    (PathEquals(identity.Executable, cpu) || PathEquals(identity.Executable, cuda)))
                    processes.Add(identity);
            }
        }
        return processes;
    }

    private ServerSession? ReadSession()
    {
        try
        {
            var session = JsonSerializer.Deserialize<ServerSession>(File.ReadAllText(SessionPath));
            return session is { Port: >= 1024 and <= 65535, ProcessId: > 0, Model: not null, ModelAlias: not null }
                ? session
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private void WriteSession(ServerSession session)
    {
        var staging = SessionPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(staging, JsonSerializer.Serialize(session));
            File.Move(staging, SessionPath, overwrite: true);
        }
        finally { File.Delete(staging); }
    }

    private static bool MatchesSession(ProcessIdentity process, ServerSession session) =>
        process.Id == session.ProcessId &&
        Math.Abs((process.StartedUtc - session.StartedUtc.ToUniversalTime()).TotalMilliseconds) <= 1;

    private string ResolveGguf(string reference, string role)
    {
        var fullPath = context.ResolvePath(reference);
        if (!string.Equals(Path.GetExtension(fullPath), ".gguf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Choose a GGUF {role} file.");
        if (!File.Exists(fullPath)) throw new FileNotFoundException($"The selected {role} file is missing.", fullPath);
        return fullPath;
    }

    private static void CheckModelShards(string model)
    {
        var names = Directory.EnumerateFiles(Path.GetDirectoryName(model)!, "*.gguf")
            .Select(path => Path.GetFileName(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ModelCatalog.ModelFiles(Path.GetFileName(model), names).Count == 0)
            throw new InvalidOperationException("Choose the first GGUF shard and keep all of its parts in the same folder.");
    }

    private void SetProcessEnvironment(ProcessStartInfo info)
    {
        foreach (var (key, folder) in new (string, string)[]
        {
            ("LLAMA_CACHE", "cache/llama"), ("CUDA_CACHE_PATH", "cache/cuda"),
            ("HF_HOME", "cache/huggingface"), ("XDG_CACHE_HOME", "cache"),
            ("TEMP", "temp"), ("TMP", "temp")
        })
        {
            var path = Path.GetFullPath(folder, root);
            Directory.CreateDirectory(path);
            info.Environment[key] = path;
        }
        info.Environment.Remove("GGML_BACKEND_PATH");
    }

    internal static void AddArguments(ProcessStartInfo info, params string[] arguments)
    {
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
    }

    internal static Process? FindProcess(int id)
    {
        try { return Process.GetProcessById(id); }
        catch (ArgumentException) { return null; }
    }

    internal static bool TryReadIdentity(Process process, out ProcessIdentity identity)
    {
        try
        {
            // Acquire a process handle before reading the image path and creation time.
            _ = process.Handle;
            var executable = process.MainModule?.FileName;
            if (executable is not null && !process.HasExited)
            {
                identity = new(process.Id, executable, process.StartTime.ToUniversalTime());
                return true;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
        identity = null!;
        return false;
    }

    internal static bool PathEquals(string lhs, string rhs) =>
        string.Equals(lhs, rhs, StringComparison.OrdinalIgnoreCase);

    private sealed record StartProfile(PortableSettings Settings, string Backend, string Executable, string Model, string? Projector, string? DocumentFolder);

    internal sealed record ProcessIdentity(int Id, string Executable, DateTime StartedUtc);

    private sealed record ServerSession(
        [property: JsonPropertyName("process_id")] int ProcessId,
        [property: JsonPropertyName("started_utc")] DateTime StartedUtc,
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("port")] int Port,
        [property: JsonPropertyName("model_alias")] string ModelAlias,
        [property: JsonPropertyName("chat_idle_seconds")] int ChatIdleSeconds = 0);
}
