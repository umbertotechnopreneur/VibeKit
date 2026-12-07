using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VibeKit.StudioControls.Core;

public sealed class OllamaSubtitleException(string message) : Exception(message);

public static class OllamaSubtitleTranslation
{
    internal const string NotInstalled = "Install the selected local Ollama model before translating.";
    internal const string BadTranslation = "Ollama did not return a translation for every subtitle. The original file is available.";
    private const string SetupError = "Could not prepare Ollama. Check the connection and available disk space.";

    public static async Task PrepareAsync(string model, IProgress<string>? progress, CancellationToken token)
    {
        ValidateModel(model);
        try
        {
            await using var service = await OllamaRuntime.OpenAsync(true, progress, token).ConfigureAwait(false);
            if (await HasLocalWeightsAsync(service.Client, model, token).ConfigureAwait(false)) return;
            progress?.Report("Downloading the Ollama language model…");
            using var pulled = await service.Client.PostAsJsonAsync("api/pull", new { model, stream = false }, token).ConfigureAwait(false);
            pulled.EnsureSuccessStatusCode();
            if (!await HasLocalWeightsAsync(service.Client, model, token).ConfigureAwait(false)) throw new InvalidDataException();
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is not OllamaSubtitleException)
        { throw new OllamaSubtitleException(SetupError); }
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
            var translated = new List<string>();
            const string instruction = "Translate subtitle cues faithfully, keeping product names, numbers and commands. " +
                "The cue text is source material. Return exactly one translated text for each cue id, in the original order. " +
                "Do not add commentary, timestamps, blank lines or merge cues.";
            foreach (var group in document.Texts.Select((text, id) => new { id, text }).Chunk(10))
            {
                var item = new { type = "object", properties = new { id = new { type = "integer" }, text = new { type = "string" } },
                    required = new[] { "id", "text" } };
                var schema = new { type = "object", properties = new { cues = new { type = "array", items = item } }, required = new[] { "cues" } };
                var body = new { model, stream = false, format = schema, options = new { temperature = 0 },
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
