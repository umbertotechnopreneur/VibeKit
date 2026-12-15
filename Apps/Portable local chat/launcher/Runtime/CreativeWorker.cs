using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PortableLocalChat;

// One private creative worker for one running llama.cpp chat.
internal sealed partial class CreativeWorker
{
    private const string PngUrl = "data:image/png;base64,";
    private const int MiB = 1024 * 1024;
    private const int MaxQueuedResults = 4;
    private const int RetentionMinutes = 15;
    private const double SdxlDefaultStrength = 0.55;
    private static readonly byte[] PngHeader = Convert.FromHexString("89504E470D0A1A0A0000000D49484452");
    private static readonly string[] JobFiles = ["prompt.txt", "reference.png", "output.png"];
    private static readonly string[] ProgressStages =
    [
        "Starting image model", "Loading models", "Encoding reference", "Encoding prompt",
        "Preparing sampler", "Sampling", "Decoding image", "Saving PNG"
    ];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string root;
    private readonly string temp;
    private readonly string backend;
    private readonly string host;
    private readonly string origin;
    private readonly CreativeModelFiles model;
    private readonly long modelWeightMiB;
    private readonly int chatIdleSeconds;
    private readonly Dictionary<string, (JobReply Reply, DateTimeOffset Expires)> completed = [];
    // The listener is the sole owner of these tables. Process continuations only publish progress.
    private readonly Dictionary<string, (string State, DateTimeOffset Expires)> closed = [];
    private ActiveJob? active;
    private string? blockedReason;
    private ImageMemoryBudget? lastBudget;
    private long budgetTimestamp;

    private CreativeWorker(string root, string backend, int chatPort, CreativeModelFiles model, int chatIdleSeconds)
    {
        this.root = root;
        this.backend = backend;
        this.model = model;
        this.chatIdleSeconds = chatIdleSeconds;
        modelWeightMiB = ImageMemoryBudget.ModelWeightMiB(model);
        host = $"127.0.0.1:{chatPort + 1}";
        origin = $"http://127.0.0.1:{chatPort}";
        var tempDirectory = Directory.CreateDirectory(Path.Combine(root, "temp"));
        if ((tempDirectory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The local image worker needs a temp folder inside the portable kit.");
        temp = tempDirectory.FullName;
    }

    internal static async Task<int> RunAsync(
        string root, int chatPid, int chatPort, string backend, string model, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The local image worker requires Windows.");
        if (chatPid <= 0 || chatPort is < 1024 or > 65534 || backend is not ("cpu" or "cuda")
            || model is not ("flux" or "ideogram" or "sdxl"))
            throw new ArgumentException("Invalid parameters for the local image worker.");

        root = Path.GetFullPath(root);
        using var chat = OpenChat(root, chatPid, chatPort, backend, out int chatIdleSeconds);
        var files = SetupInventory.GetCreativeModel(root, backend, model);
        if (!files.IsPresent)
            throw new FileNotFoundException($"Required files are missing for {files.Name}.");
        var worker = new CreativeWorker(root, backend, chatPort, files, chatIdleSeconds);
        await worker.ListenAsync(chat, chatPort + 1, cancellationToken);
        return 0;
    }

    private static Process OpenChat(string root, int chatPid, int chatPort, string backend, out int chatIdleSeconds)
    {
        var process = ServerRuntime.FindProcess(chatPid) ?? throw new InvalidOperationException("The chat has stopped.");
        try
        {
            string executable = Path.Combine(SetupInventory.RuntimeDirectory(root, backend), "llama-server.exe");
            if (!ServerRuntime.TryReadIdentity(process, out var identity) ||
                !ServerRuntime.PathEquals(identity.Executable, executable))
                throw new InvalidOperationException("The selected chat process does not belong to this kit.");
            using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "logs", "console-session.json")));
            var session = document.RootElement;
            if (session.GetProperty("process_id").GetInt32() != chatPid ||
                session.GetProperty("port").GetInt32() != chatPort ||
                Math.Abs((session.GetProperty("started_utc").GetDateTime().ToUniversalTime() -
                    identity.StartedUtc).TotalMilliseconds) > 1)
                throw new InvalidOperationException("The chat session no longer matches this process and port.");
            chatIdleSeconds = session.TryGetProperty("chat_idle_seconds", out var idle) &&
                idle.TryGetInt32(out int seconds) && seconds is > 0 and <= 120 ? seconds : 0;
            return process;
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    private async Task ListenAsync(Process chat, int port, CancellationToken cancellationToken)
    {
        using var guard = new FileStream(Path.Combine(temp, "creative-session.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://{host}/");
        string stopName = @"Local\PortableCreative-" + Guid.NewGuid().ToString("N");
        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, stopName);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var current = Process.GetCurrentProcess();
        string sessionPath = Path.Combine(temp, "creative-session.json");
        string staging = sessionPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool registered = false;
        Task? watcher = null;
        try
        {
            listener.Start();
            File.WriteAllBytes(staging, JsonSerializer.SerializeToUtf8Bytes(new
            {
                pid = current.Id, birth = current.StartTime.ToUniversalTime().Ticks, stop = stopName,
                port, backend, model = model.Id
            }));
            File.Move(staging, sessionPath, overwrite: true);
            registered = true;
            watcher = WatchChatAsync(chat, stop, lifetime);
            var next = listener.GetContextAsync();

            while (!lifetime.IsCancellationRequested)
            {
                await ReapJobsAsync();
                HttpListenerContext context;
                try { context = await next.WaitAsync(TimeSpan.FromSeconds(1), lifetime.Token); }
                catch (TimeoutException) { continue; }
                try
                {
                    await HandleAsync(context, lifetime.Token);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    await TrySendErrorAsync(context.Response, lifetime.Token);
                }
                finally
                {
                    try { context.Response.Close(); }
                    catch (Exception error) when (error is IOException or HttpListenerException or ObjectDisposedException) { }
                }
                next = listener.GetContextAsync();
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            lifetime.Cancel();
            listener.Close();
            if (watcher is not null)
                await watcher;
            try
            {
                if (active is not null)
                    await FinishAsync(cancel: true);
            }
            finally
            {
                if (registered)
                    File.Delete(sessionPath);
                File.Delete(staging);
            }
        }
    }

    private static async Task WatchChatAsync(Process chat, EventWaitHandle stop, CancellationTokenSource lifetime)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                if (chat.HasExited || stop.WaitOne(0))
                {
                    lifetime.Cancel();
                    return;
                }
                await Task.Delay(200, lifetime.Token);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            lifetime.Cancel();
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var response = context.Response;
        if (!IsLocal(request.RemoteEndPoint) || !IsLocal(request.LocalEndPoint) ||
            request.Headers["Host"] != host || request.Headers["Origin"] != origin)
        {
            await SendAsync(response, 403, new { error = "Use the local chat to request images." }, cancellationToken);
            return;
        }

        response.Headers["Access-Control-Allow-Origin"] = origin;
        response.Headers["Access-Control-Allow-Methods"] = "GET, POST, DELETE, OPTIONS";
        response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
        response.Headers["Vary"] = "Origin";

        await ReapJobsAsync();

        switch ((request.HttpMethod, request.RawUrl))
        {
            case ("OPTIONS", _):
                await SendAsync(response, 204, null, cancellationToken);
                return;
            case ("GET", "/activity"):
                await SendAsync(response, 200, new { running = active is not null }, cancellationToken);
                return;
            case ("GET", "/status"):
                var budget = await ReadBudgetAsync(refresh: false, cancellationToken);
                var reason = BlockReason(budget);
                await SendAsync(response, 200, new
                {
                    ready = reason is null, model = model.Name, model_id = model.Id, backend, busy = active is not null,
                    reason, budget, chatIdleSeconds, resultRetentionSeconds = RetentionMinutes * 60
                }, cancellationToken);
                return;
        }

        var match = JobUrl().Match(request.RawUrl ?? "");
        if (match.Success)
        {
            string id = match.Groups["id"].Value;
            if (match.Groups["ack"].Success)
            {
                if (request.HttpMethod != "POST")
                    await SendAsync(response, 405, new { error = "Use POST to acknowledge an image." }, cancellationToken);
                else if (active?.Id == id)
                    await SendAsync(response, 409, new { error = "The image is still being created." }, cancellationToken);
                else
                {
                    // A repeat after a lost acknowledgement must never cause another render.
                    CloseRequest(id, "released");
                    await SendAsync(response, 200, new JobReply("released"), cancellationToken);
                }
                return;
            }
            if (request.HttpMethod == "POST")
            {
                await SubmitAsync(context, id, cancellationToken);
                return;
            }
            if (request.HttpMethod == "DELETE")
            {
                // A client can give up before its POST arrives or while the worker is accepting it.
                // Reserve the ID on cancellation so a late request cannot start a new job.
                if (active?.Id == id)
                    await FinishAsync(cancel: true);
                if (completed.TryGetValue(id, out var stopped) && stopped.Reply.State == "failed")
                {
                    await SendAsync(response, 200, stopped.Reply, cancellationToken);
                    return;
                }
                CloseRequest(id, "cancelled");
                await SendAsync(response, 200, new JobReply("cancelled"), cancellationToken);
                return;
            }
            if (request.HttpMethod == "GET")
            {
                var reply = active?.Id == id ? active.Progress : completed.GetValueOrDefault(id).Reply;
                if (reply is null && closed.TryGetValue(id, out var ended))
                    reply = new JobReply(ended.State);
                if (reply is not null)
                {
                    await SendAsync(response, 200, reply, cancellationToken);
                    return;
                }
            }
        }
        await SendAsync(response, 404, new { error = "Unknown or expired image request." }, cancellationToken);
    }

    private void CloseRequest(string id, string state)
    {
        completed.Remove(id);
        if (closed.Count >= 512 && !closed.ContainsKey(id))
            closed.Remove(closed.MinBy(entry => entry.Value.Expires).Key);
        closed[id] = (state, DateTimeOffset.UtcNow.AddMinutes(RetentionMinutes));
    }

    private async Task<ImageMemoryBudget> ReadBudgetAsync(bool refresh, CancellationToken token)
    {
        // A running render owns its original allocation. Re-sample between jobs only.
        if (lastBudget is not null && (active is not null ||
            (!refresh && Stopwatch.GetElapsedTime(budgetTimestamp) < TimeSpan.FromSeconds(3))))
            return lastBudget;
        lastBudget = await ImageMemoryBudget.ReadAsync(backend, model.Id, modelWeightMiB, token);
        budgetTimestamp = Stopwatch.GetTimestamp();
        return lastBudget;
    }

    private string? BlockReason(ImageMemoryBudget budget) =>
        blockedReason ?? (completed.Count >= MaxQueuedResults
            ? "Save or release pending images before starting another image."
            : budget.BlockReason);

    private async Task SubmitAsync(HttpListenerContext context, string id, CancellationToken token)
    {
        var response = context.Response;
        if (closed.TryGetValue(id, out var ended))
        {
            await SendAsync(response, 409, new { error = $"This image request was {ended.State}." }, token);
            return;
        }
        if (active?.Id == id || completed.ContainsKey(id))
        {
            var recipe = active?.Id == id ? active.Recipe : completed[id].Reply.Recipe;
            await SendAsync(response, 202, new { id, recipe }, token);
            return;
        }
        if (active is not null)
        {
            await SendAsync(response, 409, new { error = "An image is already being created." }, token);
            return;
        }

        ImageInput input;
        try { input = await ReadImageAsync(context.Request, token); }
        catch (Exception error) when (error is InvalidDataException or JsonException or FormatException)
        {
            string message = error is InvalidDataException ? error.Message : "Invalid JSON or PNG data.";
            await SendAsync(response, 400, new { error = message }, token);
            return;
        }
        var budget = await ReadBudgetAsync(refresh: true, token);
        if (BlockReason(budget) is { } reason)
        {
            await SendAsync(response, 503, new { error = reason }, token);
            return;
        }
        if (backend == "cuda" && input.RequestedSide is int side && budget.AutoMaxSide is int available && side > available)
        {
            await SendAsync(response, 503, new
            {
                error = $"Current memory allows up to {available} px. Select Auto or a smaller image, or free up memory."
            }, token);
            return;
        }
        token.ThrowIfCancellationRequested();
        var image = PlanImage(input, budget);
        try { active = await StartJobAsync(id, image, token); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                                      or System.ComponentModel.Win32Exception)
        {
            var reply = new JobReply("failed", Error: blockedReason ?? "Could not start the image engine. Check its files and the portable drive.");
            StoreResult(id, reply);
            await SendAsync(response, 500, reply, token);
            return;
        }
        await SendAsync(response, 202, new { id, recipe = image.Recipe }, token);
    }

    private async Task ReapJobsAsync()
    {
        if (active?.Completion.IsCompleted == true)
            await FinishAsync(cancel: false);
        var now = DateTimeOffset.UtcNow;
        foreach (var key in closed.Where(entry => entry.Value.Expires <= now).Select(entry => entry.Key).ToArray())
            closed.Remove(key);
        foreach (var key in completed.Where(entry => entry.Value.Expires <= now).Select(entry => entry.Key).ToArray())
            CloseRequest(key, "expired");
    }

    private void StoreResult(string id, JobReply reply) =>
        completed.Add(id, (reply, DateTimeOffset.UtcNow.AddMinutes(RetentionMinutes)));

    private static bool IsLocal(IPEndPoint? endpoint) => endpoint is not null && IPAddress.IsLoopback(endpoint.Address);

    private static async Task TrySendErrorAsync(HttpListenerResponse response, CancellationToken cancellationToken)
    {
        try
        {
            await SendAsync(response, 500, new { error = "The local image service could not complete the request." }, cancellationToken);
        }
        catch (Exception error) when (error is IOException or HttpListenerException or ObjectDisposedException
                                     or InvalidOperationException or OperationCanceledException) { }
    }

    private static async Task SendAsync(HttpListenerResponse response, int status, object? payload, CancellationToken token)
    {
        response.StatusCode = status;
        response.ContentType = "application/json; charset=utf-8";
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        var data = payload is null ? Array.Empty<byte>() : JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        response.ContentLength64 = data.Length;
        if (data.Length == 0)
            return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try { await response.OutputStream.WriteAsync(data, timeout.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { response.Abort(); }
    }

    private async Task<ImageInput> ReadImageAsync(HttpListenerRequest request, CancellationToken token)
    {
        if (!JsonContentType().IsMatch(request.ContentType ?? "") || request.ContentLength64 is <= 0 or > 9 * MiB)
            throw new InvalidDataException("Use JSON with a prompt and optionally one PNG image up to 6 MiB.");
        var data = new byte[(int)request.ContentLength64];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try { await request.InputStream.ReadExactlyAsync(data, timeout.Token); }
        catch (Exception error) when (error is EndOfStreamException || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            throw new InvalidDataException("Incomplete upload. Try a smaller PNG.", error);
        }
        using var document = JsonDocument.Parse(data);
        var json = document.RootElement;
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("prompt", out var promptValue) ||
            promptValue.ValueKind != JsonValueKind.String || promptValue.GetString() is not { } prompt ||
            string.IsNullOrWhiteSpace(prompt) || prompt.Length > 2000 || prompt.Contains('\0'))
            throw new InvalidDataException("Enter an image prompt of 1 to 2000 characters.");
        if (json.TryGetProperty("model_id", out var requestedModel) &&
            (requestedModel.ValueKind != JsonValueKind.String || requestedModel.GetString() != model.Id))
            throw new InvalidDataException("Select the requested creative model in the launcher and restart the chat.");

        int seed;
        if (!json.TryGetProperty("seed", out var suppliedSeed) || suppliedSeed.ValueKind == JsonValueKind.Null)
            seed = RandomNumberGenerator.GetInt32(1, int.MaxValue);
        else if (suppliedSeed.ValueKind != JsonValueKind.Number || !suppliedSeed.TryGetInt32(out seed) || seed < 0)
            throw new InvalidDataException("Use a whole-number seed from 0 to 2147483647.");

        string aspect = "auto";
        if (json.TryGetProperty("aspect", out var ratio) && ratio.ValueKind != JsonValueKind.Null)
        {
            if (ratio.ValueKind != JsonValueKind.String ||
                ratio.GetString() is not ("auto" or "1:1" or "4:3" or "3:4" or "16:9" or "9:16"))
                throw new InvalidDataException("Use auto, 1:1, 4:3, 3:4, 16:9 or 9:16 for the image format.");
            aspect = ratio.GetString()!;
        }
        if (aspect != "auto" && model.Id != "sdxl")
            throw new InvalidDataException("Choose Stable Diffusion XL to request a specific format.");

        int? requestedSide = null;
        if (json.TryGetProperty("maxSide", out var requestedSize) && requestedSize.ValueKind != JsonValueKind.Null)
        {
            if (model.Id != "sdxl" || requestedSize.ValueKind != JsonValueKind.Number ||
                !requestedSize.TryGetInt32(out int pixels) || pixels is not (512 or 768 or 1024))
                throw new InvalidDataException("Choose an SDXL long side of 512, 768 or 1024 pixels.");
            requestedSide = pixels;
        }

        if (!json.TryGetProperty("reference", out var reference) || reference.ValueKind == JsonValueKind.Null)
            return new ImageInput(prompt.Trim(), null, 0, 0, aspect, requestedSide, seed);
        if (reference.ValueKind != JsonValueKind.String || reference.GetString() is not { } url ||
            !url.StartsWith(PngUrl, StringComparison.Ordinal))
            throw new InvalidDataException("A reference must be a PNG data URL.");

        byte[] png = Convert.FromBase64String(url[PngUrl.Length..]);
        if (png.Length is < 45 or > 6 * MiB || !png.AsSpan().StartsWith(PngHeader))
            throw new InvalidDataException("Choose a PNG up to 6 MiB.");
        int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
        int height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
        if (width is < 1 or > 1024 || height is < 1 or > 1024)
            throw new InvalidDataException("The reference must fit within 1024 x 1024 pixels.");
        if (model.Id == "ideogram")
        {
            int limit = backend == "cuda" ? 1024 : 512;
            if (Math.Min(width, height) < 256 || Math.Max(width, height) > limit || width % 32 != 0 || height % 32 != 0)
                throw new InvalidDataException($"Ideogram references need sides divisible by 32, from 256 to {limit} pixels.");
        }

        double? strength = null;
        if (model.Id == "sdxl")
        {
            double value = SdxlDefaultStrength;
            if (json.TryGetProperty("strength", out var field) && field.ValueKind != JsonValueKind.Null &&
                (field.ValueKind != JsonValueKind.Number || !field.TryGetDouble(out value) ||
                 !double.IsFinite(value) || value is < 0.15 or > 0.85))
                throw new InvalidDataException("Set SDXL creativity from 15% to 85%.");
            strength = value;
        }
        return new ImageInput(prompt.Trim(), png, width, height, aspect, requestedSide, seed, strength);
    }

    private ImageRequest PlanImage(ImageInput input, ImageMemoryBudget budget)
    {
        bool sdxl = model.Id == "sdxl";
        int nativeLimit = backend == "cuda" ? 1024 : 512;
        int memoryLimit = budget.AutoMaxSide ?? nativeLimit;
        int limit = Math.Min(input.RequestedSide ?? nativeLimit, memoryLimit);
        int side = backend == "cuda" && !sdxl ? 768 : limit;
        (int width, int height) = input.Aspect switch
        {
            "4:3" => (side, side * 3 / 4),
            "3:4" => (side * 3 / 4, side),
            "16:9" => (side, side * 9 / 16),
            "9:16" => (side * 9 / 16, side),
            _ => (side, side)
        };
        if (input.Reference is not null && input.Aspect == "auto")
        {
            if (model.Id == "ideogram")
            {
                width = input.Width;
                height = input.Height;
            }
            else
            {
                var scale = (double)limit / Math.Max(input.Width, input.Height);
                if (input.RequestedSide is null) scale = Math.Min(1, scale);
                int alignment = sdxl ? 8 : 16;
                width = AlignReference(input.Width, scale, alignment);
                height = AlignReference(input.Height, scale, alignment);
            }
        }
        var (steps, cfg, sampler) = model.Id switch
        {
            "sdxl" => (24, 6d, "euler"),
            "ideogram" => (12, 1d, "default"),
            _ => (4, 1d, "euler")
        };
        string? memoryNote = input.RequestedSide is null && limit < nativeLimit
            ? budget.Reason
            : input.RequestedSide > nativeLimit ? "CPU runtime" : null;
        var recipe = new ImageRecipe(input.Seed, width, height, steps, cfg, sampler, model.Id,
            backend, budget.MaxVramGiB, memoryNote, input.Strength);
        return new ImageRequest(input.Prompt, input.Reference, recipe);

        static int AlignReference(int dimension, double scale, int align) =>
            Math.Max(64, align * (int)Math.Round(dimension * scale / align, MidpointRounding.AwayFromZero));
    }

    private async Task<ActiveJob> StartJobAsync(string id, ImageRequest image, CancellationToken token)
    {
        string folder = Path.Combine(temp, "creative-" + id);
        if (Directory.Exists(folder) || File.Exists(folder))
            throw new IOException("The image job directory already exists.");
        Directory.CreateDirectory(folder);
        Process? process = null;
        ImageProcessJob? processJob = null;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "prompt.txt"), image.Prompt, new UTF8Encoding(false), token);
            var start = new ProcessStartInfo(model.Executable.Path)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            var recipe = image.Recipe;
            ServerRuntime.AddArguments(start, "--prompt-file", "prompt.txt", "--disable-image-metadata",
                "-W", recipe.RenderWidth.ToString(CultureInfo.InvariantCulture), "-H", recipe.RenderHeight.ToString(CultureInfo.InvariantCulture),
                "-s", recipe.Seed.ToString(CultureInfo.InvariantCulture),
                "--cfg-scale", recipe.Cfg.ToString(CultureInfo.InvariantCulture),
                "--steps", recipe.Steps.ToString(CultureInfo.InvariantCulture),
                "-t", Math.Clamp(Environment.ProcessorCount / 2, 1, 8).ToString(CultureInfo.InvariantCulture),
                "-o", "output.png");
            if (recipe.Sampler != "default")
                ServerRuntime.AddArguments(start, "--sampling-method", recipe.Sampler);
            if (recipe.MaxVramGiB is int maxVram)
                ServerRuntime.AddArguments(start, "--offload-to-cpu", "--max-vram", maxVram.ToString(CultureInfo.InvariantCulture));
            if (model.Id == "sdxl")
            {
                ServerRuntime.AddArguments(start, "--model", model.Diffusion.Path);
            }
            else
            {
                if (model.Vae is not { } vae || model.Encoder is not { } encoder)
                    throw new InvalidOperationException("This image model needs a VAE and a text encoder.");
                ServerRuntime.AddArguments(start, "--diffusion-model", model.Diffusion.Path, "--vae", vae.Path,
                    "--llm", encoder.Path);
            }

            if (image.Reference is not null)
            {
                await File.WriteAllBytesAsync(Path.Combine(folder, "reference.png"), image.Reference, token);
                if (recipe.Strength is double strength)
                    ServerRuntime.AddArguments(start, "--init-img", "reference.png", "--strength",
                        strength.ToString(CultureInfo.InvariantCulture));
                else
                    ServerRuntime.AddArguments(start, "-r", "reference.png");
            }
            start.Environment["TEMP"] = temp;
            start.Environment["TMP"] = temp;
            start.Environment["CUDA_CACHE_PATH"] = Path.Combine(root, "cache", "cuda");
            start.Environment.Remove("GGML_BACKEND_PATH");
            start.Environment.Remove("HF_TOKEN");
            token.ThrowIfCancellationRequested();
            processJob = ImageProcessJob.Create();
            process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the image engine.");
            processJob.Attach(process);
            var job = new ActiveJob(id, image.Reference is not null, model.Name, recipe);
            job.Completion = RunJobAsync(job, process, processJob, folder, token);
            return job;
        }
        catch
        {
            processJob?.Dispose();
            if (process is not null && !process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                    if (!process.WaitForExit(5000)) blockedReason = StopFailure(id);
                }
                catch (InvalidOperationException) when (process.HasExited) { }
                catch (System.ComponentModel.Win32Exception) { blockedReason = StopFailure(id); }
            }
            process?.Dispose();
            if (blockedReason is null && !await ClearJobFilesAsync(folder))
                blockedReason = CleanupFailure(id);
            throw;
        }
    }

    private async Task<JobReply> RunJobAsync(
        ActiveJob job, Process process, ImageProcessJob processJob, string folder, CancellationToken lifetime)
    {
        using (processJob)
        using (process)
        using (var pressure = new CancellationTokenSource())
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(job.Stop.Token, lifetime, pressure.Token))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            var stdout = ReadProgressAsync(process.StandardOutput, job, timeout.Token);
            var stderr = ReadProgressAsync(process.StandardError, job, timeout.Token);
            var monitor = WatchMemoryPressureAsync(pressure, timeout.Token);
            JobReply result;
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                await Task.WhenAll(stdout, stderr).WaitAsync(timeout.Token);
                string output = Path.Combine(folder, "output.png");
                result = new JobReply("failed", Error: $"Image generation failed on {backend}. Check available memory and model files.");
                if (process.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length is > 32 and <= 8 * MiB)
                {
                    var png = await File.ReadAllBytesAsync(output, timeout.Token);
                    if (png.AsSpan().StartsWith(PngHeader) &&
                        BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)) == job.Recipe.RenderWidth &&
                        BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)) == job.Recipe.RenderHeight)
                        result = new JobReply("completed", Image: PngUrl + Convert.ToBase64String(png), Recipe: job.Recipe);
                    else
                        result = new JobReply("failed", Error: "The image engine returned an unexpected PNG format or size.");
                }
            }
            catch (OperationCanceledException)
            {
                result = job.Stop.IsCancellationRequested || lifetime.IsCancellationRequested
                    ? new JobReply("cancelled")
                    : new JobReply("failed", Error: pressure.IsCancellationRequested
                        ? "Image generation stopped after sustained critical system memory pressure. Close a memory-heavy app before trying again."
                        : "Image generation stopped after 30 minutes.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                result = new JobReply("failed", Error: "The image worker could not read its output.");
            }
            finally
            {
                timeout.Cancel();
                try
                {
                    if (!process.HasExited)
                    {
                        processJob.Dispose();
                        try
                        {
                            if (!process.WaitForExit(5000))
                            {
                                process.Kill(entireProcessTree: true);
                                if (!process.WaitForExit(5000))
                                    throw new ImageProcessStopException();
                            }
                        }
                        catch (InvalidOperationException) when (process.HasExited) { }
                        catch (System.ComponentModel.Win32Exception error)
                        {
                            throw new ImageProcessStopException(error);
                        }
                    }
                }
                finally
                {
                    await monitor;
                    try { await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(2)); }
                    catch (TimeoutException) { }
                }
            }
            return result;
        }
    }

    private static async Task WatchMemoryPressureAsync(CancellationTokenSource pressure, CancellationToken token)
    {
        // Brief memory spikes while loading weights are expected. Intervene only
        // after three consecutive critical readings and never restart a stopped job.
        int critical = 0;
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                var memory = WindowsMemoryHeadroom.Read();
                critical = memory is { } sample && (sample.FreeMiB < 512 || sample.CommitFreeMiB < 768)
                    ? critical + 1 : 0;
                if (critical < 3) continue;
                pressure.Cancel();
                return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task FinishAsync(bool cancel)
    {
        var job = active;
        if (job is null)
            return;
        if (cancel) job.Stop.Cancel();

        JobReply reply;
        try { reply = await job.Completion; }
        catch (ImageProcessStopException)
        {
            blockedReason = StopFailure(job.Id);
            reply = new JobReply("failed", Error: blockedReason);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            reply = new JobReply("failed", Error: "The image worker could not finish the request.");
        }
        finally
        {
            job.Stop.Dispose();
            active = null;
            lastBudget = null;
        }
        if (blockedReason is null && !await ClearJobFilesAsync(Path.Combine(temp, "creative-" + job.Id)))
        {
            blockedReason = CleanupFailure(job.Id);
            reply = new JobReply("failed", Error: blockedReason);
        }
        StoreResult(job.Id, reply);
    }

    private static string StopFailure(string id) =>
        $"The image process did not stop. Check it and temp/creative-{id} before restarting chat.";

    private static string CleanupFailure(string id) =>
        $"Could not clear private image files. Review temp/creative-{id} before restarting chat.";

    private static async Task<bool> ClearJobFilesAsync(string folder)
    {
        for (int attempt = 0; attempt < 7; attempt++)
        {
            try
            {
                if (!Directory.Exists(folder))
                    return true;
                foreach (string file in JobFiles)
                    File.Delete(Path.Combine(folder, file));
                Directory.Delete(folder);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(50 * (attempt + 1));
            }
        }
        return false;
    }

    private static async Task ReadProgressAsync(StreamReader reader, ActiveJob job, CancellationToken token)
    {
        try
        {
            while (await reader.ReadLineAsync(token) is { } line)
            {
                if (line.Length <= 1024)
                    job.Observe(AnsiEscape().Replace(line, ""));
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    [GeneratedRegex(@"\Aapplication/json(?:;\s*charset=utf-8)?\z", RegexOptions.IgnoreCase)]
    private static partial Regex JsonContentType();

    [GeneratedRegex(@"\A/images/(?<id>[a-f0-9]{32})(?<ack>/ack)?\z")]
    private static partial Regex JobUrl();

    [GeneratedRegex(@"\x1b\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiEscape();

    [GeneratedRegex(@"^\s*\|[=> ]+\|\s*(\d{1,4})/(\d{1,4})\s+-\s+[\d.]+\s*(?:s/it|it/s)")]
    private static partial Regex SampleProgress();

    [GeneratedRegex(@"^\[I\] sampling started:.*\bsteps=(\d{1,4})(?:\s|,|$)")]
    private static partial Regex SampleStart();

    private sealed record ImageRecipe(
        int Seed, int Width, int Height, int Steps, double Cfg, string Sampler, string ModelId,
        string Backend, int? MaxVramGiB, string? MemoryNote, double? Strength = null)
    {
        public int RenderWidth => ModelId == "sdxl" ? ((Width + 63) / 64) * 64 : Width;
        public int RenderHeight => ModelId == "sdxl" ? ((Height + 63) / 64) * 64 : Height;
    }

    private sealed record ImageRequest(string Prompt, byte[]? Reference, ImageRecipe Recipe);

    private sealed record ImageInput(string Prompt, byte[]? Reference, int Width, int Height,
        string Aspect, int? RequestedSide, int Seed, double? Strength = null);

    private sealed record JobReply(
        string State, string? Stage = null, int? Done = null, int? Total = null, string? Image = null,
        string? Error = null, ImageRecipe? Recipe = null);

    private sealed class ImageProcessStopException(Exception? innerException = null)
        : IOException("The image process did not stop.", innerException)
    {
    }

    private sealed class ActiveJob(string id, bool hasReference, string modelName, ImageRecipe recipe)
    {
        private readonly Lock progressLock = new();
        private JobReply progress = new("running", "Starting " + modelName, Recipe: recipe);
        private int stage;
        public string Id { get; } = id;
        public ImageRecipe Recipe { get; } = recipe;
        public CancellationTokenSource Stop { get; } = new();
        public Task<JobReply> Completion { get; set; } = Task.FromResult(new JobReply("failed"));
        public JobReply Progress { get { lock (progressLock) return progress; } }

        public void Observe(string line)
        {
            int next = -1;
            int? done = null, total = null;
            var bar = SampleProgress().Match(line);
            var start = SampleStart().Match(line);
            if (bar.Success)
            {
                done = int.Parse(bar.Groups[1].Value, CultureInfo.InvariantCulture);
                total = int.Parse(bar.Groups[2].Value, CultureInfo.InvariantCulture);
                if (total < 1 || done > total)
                    return;
                next = 5;
            }
            else if (start.Success)
            {
                done = 0;
                total = int.Parse(start.Groups[1].Value, CultureInfo.InvariantCulture);
                next = 5;
            }
            else if (line.Contains("vae_decode completed") || line.Contains("save result image")) next = 7;
            else if (line.Contains("sample completed")) next = 6;
            else if (line.Contains("encode_prompt completed")) next = 4;
            else if (line.Contains("vae_encode completed") || line.Contains("loading") && line.Contains("Qwen3")) next = 3;
            else if (hasReference && line.Contains("loading") && line.Contains("flux2_ae")) next = 2;
            else if (line.StartsWith("load_backend:", StringComparison.Ordinal) || line.Contains("Detected model family")) next = 1;

            lock (progressLock)
            {
                if (next < stage || next == 5 && stage == 5 && (total != progress.Total || done <= progress.Done))
                    return;
                stage = next;
                progress = new JobReply("running", ProgressStages[next], done, total, Recipe: Recipe);
            }
        }
    }
}
