using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PortableLocalChat;

internal sealed class LauncherContext
{
    private static readonly JsonSerializerOptions SettingsFormat = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        WriteIndented = true
    };

    public LauncherContext(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!File.Exists(SettingsPath))
            throw new InvalidOperationException($"No portable kit found at {Root}. A kit contains settings.json.");
    }

    public string Root { get; }
    private string SettingsPath => Path.Combine(Root, "settings.json");

    public PortableSettings LoadSettings()
    {
        using var reader = new StreamReader(SettingsPath, detectEncodingFromByteOrderMarks: true);
        var settings = JsonSerializer.Deserialize<PortableSettings>(reader.ReadToEnd(), SettingsFormat)
            ?? throw new InvalidOperationException("settings.json is empty.");
        settings.Validate();
        return settings;
    }

    public void SaveSettings(PortableSettings settings)
    {
        settings.Validate();
        var pending = Path.Combine(Root, $".settings-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings, SettingsFormat);
                stream.Flush(flushToDisk: true);
            }
            File.Move(pending, SettingsPath, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    public string ResolvePath(string path) => Path.GetFullPath(path, Root);

    public string ToKitPath(string path)
    {
        var absolute = ResolvePath(path);
        var relative = Path.GetRelativePath(Root, absolute);
        return relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || Path.IsPathRooted(relative) ? absolute : relative;
    }

    public string ValidateDocumentsFolder(string folder)
    {
        var directory = new DirectoryInfo(ResolvePath(folder));
        if (!directory.Exists)
            throw new InvalidOperationException("Choose an existing document folder.");
        for (DirectoryInfo? current = directory; current is not null; current = current.Parent)
        {
            if (current.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("Choose a document folder without junctions or symbolic links.");
        }
        return directory.FullName;
    }
}

internal sealed class PortableSettings
{
    public int Port { get; set; } = 8080;
    public string ModelAlias { get; set; } = "local-model";
    public int ContextSize { get; set; } = 16384;
    public string GpuLayers { get; set; } = "auto";
    public string CacheType { get; set; } = "f16";
    public bool AdaptiveModelMemory { get; set; } = true;
    public string RuntimeBackend { get; set; } = "cpu";
    public string SelectedModel { get; set; } = "";
    public string SelectedProjector { get; set; } = "";
    public string DocumentsFolder { get; set; } = "";
    public bool CreativeEnabled { get; set; }
    public string CreativeModel { get; set; } = "flux";

    [JsonExtensionData]
    public Dictionary<string, JsonElement> OtherSettings { get; set; } = [];

    public void Validate()
    {
        if (Port is < 1024 or > 65535 || (CreativeEnabled && Port == 65535))
            throw new InvalidOperationException(CreativeEnabled
                ? "Use a port from 1024 to 65534 while the image service is enabled."
                : "Use a port from 1024 to 65535.");
        if (ContextSize is < 512 or > 262144)
            throw new InvalidOperationException("Context must be between 512 and 262144 tokens.");
        if (!Regex.IsMatch(ModelAlias ?? "", @"\A[A-Za-z0-9._-]+\z", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Use only letters, digits, dots, underscores and hyphens in the API model name.");

        RuntimeBackend = NormalizeChoice(RuntimeBackend, "Backend", ["cpu", "cuda"]);
        CacheType = NormalizeChoice(CacheType, "KV cache", ["f16", "q8_0", "q4_0"]);
        CreativeModel = NormalizeChoice(CreativeModel, "Creative model", SetupInventory.CreativeModelIds);
        GpuLayers = (GpuLayers ?? "").ToLowerInvariant();
        if (GpuLayers is not ("auto" or "all")
            && (!int.TryParse(GpuLayers, out var layers) || layers < 0))
            throw new InvalidOperationException("GPU layers must be auto, all, or a nonnegative integer.");
        SelectedModel ??= "";
        SelectedProjector ??= "";
        DocumentsFolder ??= "";
    }

    private static string NormalizeChoice(string? value, string label, IReadOnlyCollection<string> choices)
    {
        var normalized = value?.ToLowerInvariant();
        if (normalized is null || !choices.Contains(normalized))
            throw new InvalidOperationException($"{label} must be {string.Join(" or ", choices)}.");
        return normalized;
    }
}
