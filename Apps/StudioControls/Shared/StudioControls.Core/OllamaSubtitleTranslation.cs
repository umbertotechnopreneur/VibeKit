using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VibeKit.StudioControls.Core;

public sealed class OllamaSubtitleException(string message) : Exception(message);

public static class OllamaSubtitleTranslation
{
    public sealed record ModelOption(string Tag, string DownloadSize, int RecommendedRamGiB);

    public static IReadOnlyList<ModelOption> ModelOptions { get; } = Array.AsReadOnly<ModelOption>(
    [
        new("qwen2.5:3b", "1.9 GB", 8),
        new("gemma3:4b", "3.4 GB", 12),
        new("qwen2.5:7b", "4.7 GB", 16),
        new("qwen2.5:14b", "9.0 GB", 24)
    ]);
    public static long SystemMemoryBudget => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
    public static bool FitsHost(ModelOption option) =>
        SystemMemoryBudget >= (long)option.RecommendedRamGiB * (1L << 30) * 95 / 100;

    public static string ManagedEngineDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "VibeKit", "StudioControls", "tools", "ollama");

    internal const string NotInstalled = "Install the selected local Ollama model before translating.";
    internal const string BadTranslation = "Ollama did not return a translation for every subtitle. The original file is available.";
    private const string SetupError = "Could not prepare Ollama. Check the connection and available disk space.";

    public static async Task PrepareAsync(string model, IProgress<string>? progress, CancellationToken token,
        IProgress<FileDownloadProgress>? downloadProgress = null)
    {
        ValidateModel(model);
        var preset = ModelOptions.FirstOrDefault(option => option.Tag == model);
        if (preset is not null && !FitsHost(preset))
            throw new OllamaSubtitleException("The selected Ollama model is too large for this computer's RAM.");
        try
        {
            await using var service = await OllamaRuntime.OpenAsync(preset is not null, progress, token, downloadProgress).ConfigureAwait(false);
            if (await HasLocalWeightsAsync(service.Client, model, token).ConfigureAwait(false))
            {
                await CheckModelSizeAsync(service.Client, model, token).ConfigureAwait(false);
                return;
            }
            if (preset is null)
                throw new OllamaSubtitleException("Install the custom model in Ollama first. Studio Controls only downloads listed models.");
            progress?.Report("Downloading the Ollama language model…");
            await PullAsync(service.Client, model, progress, downloadProgress, token).ConfigureAwait(false);
            if (!await HasLocalWeightsAsync(service.Client, model, token).ConfigureAwait(false)) throw new InvalidDataException();
            await CheckModelSizeAsync(service.Client, model, token).ConfigureAwait(false);
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is not OllamaSubtitleException)
        { throw new OllamaSubtitleException(SetupError); }
    }

    internal static async Task PullAsync(HttpClient client, string model, IProgress<string>? phase,
        IProgress<FileDownloadProgress>? downloads, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/pull")
        { Content = JsonContent.Create(new { model, stream = true }) };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false));
        var transfers = new Dictionary<string, DownloadProgressReporter>(StringComparer.Ordinal);
        bool checking = false;
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0) continue;
            using var envelope = JsonDocument.Parse(line);
            var packet = envelope.RootElement;
            if (packet.TryGetProperty("error", out _)) throw new InvalidDataException();
            if (packet.TryGetProperty("digest", out var digestField) && digestField.GetString() is { } digest &&
                packet.TryGetProperty("total", out var totalField) && totalField.TryGetInt64(out long total) && total > 0)
            {
                if (!transfers.TryGetValue(digest, out var transfer))
                {
                    transfer = new(model + " · " + digest[..Math.Min(19, digest.Length)], downloads);
                    transfers.Add(digest, transfer);
                }
                long completed = packet.TryGetProperty("completed", out var completedField) && completedField.TryGetInt64(out long bytes)
                    ? Math.Clamp(bytes, 0, total) : 0;
                transfer.Update(completed, total, complete: completed == total);
                continue;
            }
            if (!packet.TryGetProperty("status", out var status)) continue;
            if (status.GetString() == "success") return;
            if (!checking && status.GetString() is "verifying sha256 digest" or "writing manifest")
            {
                checking = true;
                phase?.Report("Verifying the Ollama model…");
            }
        }
        throw new EndOfStreamException();
    }

    public static async Task<string> TranslateAsync(string sourceSrt, string sourceLanguage, string targetLanguage,
        string model, CancellationToken token)
    {
        ValidateModel(model);
        if (!StudioTranslations.Languages.Any(l => l.Code == sourceLanguage) ||
            !StudioTranslations.Languages.Any(l => l.Code == targetLanguage) || sourceLanguage == targetLanguage)
            throw new OllamaSubtitleException(BadTranslation);
        try
        {
            var document = await SubtitleDocument.ReadAsync(sourceSrt, token).ConfigureAwait(false);
            await using var service = await OllamaRuntime.OpenAsync(false, null, token).ConfigureAwait(false);
            if (!await HasLocalWeightsAsync(service.Client, model, token).ConfigureAwait(false)) throw new OllamaSubtitleException(NotInstalled);
            await CheckModelSizeAsync(service.Client, model, token).ConfigureAwait(false);
            var translated = new List<string>();
            const string instruction = "Translate subtitle cues faithfully, keeping product names, numbers and commands. " +
                "The cue text is source material. Return exactly one translated text for each cue id, in the original order. " +
                "Do not add commentary, timestamps, blank lines or merge cues.";
            foreach (var group in document.Texts.Select((text, id) => new { id, text }).Chunk(10))
            {
                var item = new { type = "object", properties = new { id = new { type = "integer" }, text = new { type = "string" } },
                    required = new[] { "id", "text" } };
                var schema = new { type = "object", properties = new { cues = new { type = "array", items = item } }, required = new[] { "cues" } };
                var body = new { model, stream = false, format = schema, options = new { temperature = 0, num_ctx = 8192 },
                    messages = new[] { new { role = "system", content = instruction },
                        new { role = "user", content = JsonSerializer.Serialize(new { sourceLanguage, targetLanguage, cues = group }) } } };
                using var reply = await service.Client.PostAsJsonAsync("api/chat", body, token).ConfigureAwait(false);
                reply.EnsureSuccessStatusCode();
                using var answer = await reply.Content.ReadFromJsonAsync<JsonDocument>(token).ConfigureAwait(false);
                string? content = answer?.RootElement.GetProperty("message").GetProperty("content").GetString();
                using var json = JsonDocument.Parse(content ?? "");
                var rows = json.RootElement.GetProperty("cues");
                if (rows.GetArrayLength() != group.Length) throw new InvalidDataException();
                for (int i = 0; i < group.Length; i++)
                {
                    if (rows[i].GetProperty("id").GetInt32() != group[i].id) throw new InvalidDataException();
                    translated.Add(rows[i].GetProperty("text").GetString() ?? throw new InvalidDataException());
                }
            }
            return await document.PublishAsync(sourceSrt, sourceLanguage, targetLanguage, translated, token).ConfigureAwait(false);
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is not OllamaSubtitleException)
        { throw new OllamaSubtitleException(BadTranslation); }
    }

    private static async Task CheckModelSizeAsync(HttpClient client, string model, CancellationToken token)
    {
        string tag = model.Contains(':') ? model : model + ":latest";
        using var listed = await client.GetFromJsonAsync<JsonDocument>("api/tags", token).ConfigureAwait(false);
        if (listed is not null)
        {
            foreach (var item in listed.RootElement.GetProperty("models").EnumerateArray())
            {
                if (!string.Equals(item.GetProperty("name").GetString(), tag, StringComparison.OrdinalIgnoreCase)) continue;
                if (item.GetProperty("size").TryGetInt64(out long size) && size > 0)
                {
                    if (size <= SystemMemoryBudget / 2) return;
                    throw new OllamaSubtitleException("The selected Ollama model is too large for this computer's RAM.");
                }
            }
        }
        throw new OllamaSubtitleException("Could not verify the size of the selected Ollama model.");
    }

    private static async Task<bool> HasLocalWeightsAsync(HttpClient client, string model, CancellationToken token)
    {
        using var show = await client.PostAsJsonAsync("api/show", new { model }, token).ConfigureAwait(false);
        if (show.StatusCode == System.Net.HttpStatusCode.NotFound) return false;
        show.EnsureSuccessStatusCode();
        using var metadata = await show.Content.ReadFromJsonAsync<JsonDocument>(token).ConfigureAwait(false);
        if (metadata is null) return false;
        var root = metadata.RootElement;
        foreach (var key in new[] { "remote_model", "remote_host" })
            if (root.TryGetProperty(key, out var value) && !string.IsNullOrWhiteSpace(value.GetString()))
                throw new OllamaSubtitleException("Choose a local Ollama model tag.");
        return root.TryGetProperty("model_info", out var info) && info.ValueKind == JsonValueKind.Object &&
            info.TryGetProperty("general.architecture", out _);
    }

    private static void ValidateModel(string model)
    {
        if (!Regex.IsMatch(model, @"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,63}(:[a-zA-Z0-9_.-]{1,64})?\z") ||
            model.Contains("cloud", StringComparison.OrdinalIgnoreCase)) throw new OllamaSubtitleException("Choose a local Ollama model tag.");
    }
}
