using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PortableLocalChat;

internal sealed record ModelPreset(
    string Category, string Name, string Description, string Repository,
    string Model, string Projector = "");

internal sealed record ModelAsset(string Name, long Bytes, string Sha256);
internal sealed record ModelVariant(string Name, IReadOnlyList<ModelAsset> Files)
{
    internal long Bytes => Files.All(file => file.Bytes > 0) ? Files.Sum(file => file.Bytes) : 0;
}

internal sealed record ModelRepository(
    string Name, string Revision, IReadOnlyList<ModelVariant> Models, IReadOnlyList<ModelAsset> Projectors);

internal static partial class ModelCatalog
{
    internal static IReadOnlyList<ModelPreset> Presets { get; } =
    [
        new("Vision", "Qwen3-VL 8B", "Recommended for images and scans", "Qwen/Qwen3-VL-8B-Instruct-GGUF",
            "Qwen3VL-8B-Instruct-Q4_K_M.gguf", "mmproj-Qwen3VL-8B-Instruct-Q8_0.gguf"),
        new("Vision", "Qwen2.5-VL 3B", "Smaller vision model", "ggml-org/Qwen2.5-VL-3B-Instruct-GGUF",
            "Qwen2.5-VL-3B-Instruct-Q4_K_M.gguf", "mmproj-Qwen2.5-VL-3B-Instruct-Q8_0.gguf"),
        new("Vision", "Gemma 3 4B", "Gemma model terms apply", "ggml-org/gemma-3-4b-it-GGUF",
            "gemma-3-4b-it-Q4_K_M.gguf", "mmproj-model-f16.gguf"),
        new("Text", "Qwen3 4B", "General chat", "Qwen/Qwen3-4B-GGUF", "Qwen3-4B-Q4_K_M.gguf"),
        new("Text", "Qwen3 8B", "Larger text model", "Qwen/Qwen3-8B-GGUF", "Qwen3-8B-Q4_K_M.gguf"),
        new("Text", "Gemma 3 1B", "Lightweight chat. Gemma model terms apply", "ggml-org/gemma-3-1b-it-GGUF",
            "gemma-3-1b-it-Q4_K_M.gguf"),
        new("Text", "SmolLM2 1.7B", "Lightweight chat, primarily English", "HuggingFaceTB/SmolLM2-1.7B-Instruct-GGUF",
            "smollm2-1.7b-instruct-q4_k_m.gguf"),
        new("Advanced", "Qwen3.5 9B", "Vision. Compatibility unverified", "William-WSDS/Qwen3.5-9B-GGUF",
            "Qwen3.5-9B-Q4_K_M.gguf", "mmproj-Qwen3.5-9B-F16.gguf"),
        new("Advanced", "Qwen3.8 27B", "Vision. Compatibility unverified", "ggml-org/Qwen3.8-27B-GGUF",
            "Qwen3.8-27B-Q4_K_M.gguf", "mmproj-Qwen3.8-27B-Q8_0.gguf"),
        new("Advanced", "Qwen3.5 35B-A3B", "Vision and MoE. Compatibility unverified", "unsloth/Qwen3.5-35B-A3B-GGUF",
            "Qwen3.5-35B-A3B-Q4_K_M.gguf", "mmproj-F16.gguf")
    ];

    internal static HttpClient Http { get; } = new() { Timeout = TimeSpan.FromSeconds(40) };

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9][A-Za-z0-9_.-]*$")]
    private static partial Regex RepositoryName();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*\.gguf$", RegexOptions.IgnoreCase)]
    internal static partial Regex AssetName();

    [GeneratedRegex(@"^[0-9a-f]{40}$", RegexOptions.IgnoreCase)]
    internal static partial Regex RevisionHash();

    [GeneratedRegex(@"^[0-9a-f]{64}$", RegexOptions.IgnoreCase)]
    internal static partial Regex Sha256();

    [GeneratedRegex(@"^(.*)-(\d{5})-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase)]
    private static partial Regex ShardName();

    internal static bool IsProjector(string name) => name.StartsWith("mmproj", StringComparison.OrdinalIgnoreCase);

    internal static bool IsModelEntry(string name)
    {
        if (!Path.GetExtension(name).Equals(".gguf", StringComparison.OrdinalIgnoreCase) || IsProjector(name) ||
            name.StartsWith("mtp-", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("dflash-", StringComparison.OrdinalIgnoreCase))
            return false;

        var shard = ShardName().Match(name);
        return !shard.Success || shard.Groups[2].Value == "00001";
    }

    internal static IReadOnlyList<string> ModelFiles(string entry, HashSet<string> available)
    {
        var match = ShardName().Match(entry);
        if (!match.Success)
            return [entry];

        int count = int.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
        if (match.Groups[2].Value != "00001" || count < 1 || count > available.Count)
            return [];

        var names = new List<string>(count);
        for (int index = 1; index <= count; index++)
        {
            string candidate = FormattableString.Invariant($"{match.Groups[1].Value}-{index:D5}-of-{count:D5}.gguf");
            if (!available.TryGetValue(candidate, out var actual))
                return [];
            names.Add(actual);
        }
        return names;
    }

    internal static async Task<ModelRepository> LoadAsync(string repository, CancellationToken cancellationToken)
    {
        if (!RepositoryName().IsMatch(repository) || repository.Length > 192)
            throw new InvalidOperationException("Enter the Hugging Face repository as owner/name.");

        using var response = await Http.GetAsync(
            $"https://huggingface.co/api/models/{repository}?blobs=true", cancellationToken);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            throw new InvalidOperationException("This repository requires access on Hugging Face. Use an accessible public repository or copy your licensed files into models.");
        response.EnsureSuccessStatusCode();
        using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(content, cancellationToken: cancellationToken);
        var json = document.RootElement;
        string revision = ReadString(json, "sha");
        if (!RevisionHash().IsMatch(revision))
            throw new InvalidDataException("Hugging Face did not return a valid repository revision.");

        var files = new Dictionary<string, ModelAsset>(StringComparer.OrdinalIgnoreCase);
        if (json.TryGetProperty("siblings", out var siblings) && siblings.ValueKind == JsonValueKind.Array)
        {
            foreach (var sibling in siblings.EnumerateArray())
            {
                string name = ReadString(sibling, "rfilename");
                if (!AssetName().IsMatch(name))
                    continue;
                string hash = sibling.TryGetProperty("lfs", out var lfs) ? ReadString(lfs, "sha256") : "";
                long bytes = sibling.TryGetProperty("size", out var size) &&
                    size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out long value) ? value : 0;
                if (!files.TryAdd(name, new ModelAsset(name, Math.Max(0, bytes), hash)))
                    throw new InvalidDataException("The repository contains filenames that conflict on Windows.");
            }
        }

        var names = new HashSet<string>(files.Keys, StringComparer.OrdinalIgnoreCase);
        var models = files.Values
            .Where(file => IsModelEntry(file.Name))
            .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .Select(file => new ModelVariant(file.Name, ModelFiles(file.Name, names).Select(name => files[name]).ToArray()))
            .Where(variant => variant.Files.Count > 0)
            .ToArray();
        if (models.Length == 0)
            throw new InvalidOperationException("This repository has no complete top-level GGUF models.");

        return new ModelRepository(repository, revision, models,
            files.Values.Where(file => IsProjector(file.Name)).OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static string ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() ?? "" : "";

    internal static string FormatSize(long bytes) =>
        bytes > 0 ? $"{bytes / 1_000_000_000d:0.00} GB" : "Size unavailable";
}
