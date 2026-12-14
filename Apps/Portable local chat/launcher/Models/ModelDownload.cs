using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PortableLocalChat;

internal sealed record ModelImport(string ModelPath, string ProjectorPath, bool Reused);

internal static class ModelDownload
{
    internal static async Task<ModelImport> InstallAsync(
        string root, ModelRepository repository, ModelVariant model, ModelAsset? projector,
        Action<string> report, CancellationToken cancellationToken)
    {
        ModelAsset[] files = projector is null ? model.Files.ToArray() : [.. model.Files, projector];
        if (!ModelCatalog.RevisionHash().IsMatch(repository.Revision) || files.Length == 0 ||
            files.Any(file => file.Bytes <= 0 || !ModelCatalog.AssetName().IsMatch(file.Name)
                || !ModelCatalog.Sha256().IsMatch(file.Sha256)))
            throw new InvalidDataException("Hugging Face did not provide verified download metadata for every selected file.");

        using var installLock = SetupTransfer.Lock(root);
        string models = CreateLocalDirectory(root, "models");
        report("Checking for a verified copy");
        string? previous = await FindVerifiedCopyAsync(models, repository, files, cancellationToken);
        if (previous is not null)
            return CreateResult(previous, model.Name, projector?.Name, true);

        string defender = SetupTransfer.FindDefender();
        string identity = repository.Name + "|" + repository.Revision + "|" +
            string.Join('|', files.Select(file => file.Name + ":" + file.Sha256).Order(StringComparer.Ordinal));
        string importName = "model-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
        string downloads = CreateLocalDirectory(root, "downloads");
        string staging = Path.Combine(downloads, importName);
        SetupTransfer.AssertOrdinaryPath(staging);
        Directory.CreateDirectory(staging);
        var expected = files.Select(file => file.Name).Append("source.json").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Directory.EnumerateFileSystemEntries(staging).Any(path =>
                !expected.Contains(Path.GetFileName(path)) || Directory.Exists(path)
                || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
            throw new IOException($"Unexpected files in the staging folder: {staging}");

        string target = Path.Combine(models, repository.Name.Replace("/", "--", StringComparison.Ordinal) +
            "-model-" + Guid.NewGuid().ToString("N"));
        foreach (var file in files)
        {
            var staged = Path.Combine(staging, file.Name);
            var stagedFile = new FileInfo(staged);
            if (stagedFile.Exists)
            {
                report($"Checking the staged copy of {file.Name}");
                if (stagedFile.Length == file.Bytes && await CheckHashAsync(staged, file.Sha256, cancellationToken))
                    continue;
                stagedFile.Delete();
            }

            var verified = await SetupTransfer.DownloadAsync(root, file.Name, AssetUrl(repository, file), file.Bytes,
                file.Sha256, report, cancellationToken);
            File.Move(verified, staged);
        }

        report("Scanning the downloaded files with Microsoft Defender");
        await SetupTransfer.ScanAsync(defender, staging, cancellationToken);
        var source = new
        {
            repository = repository.Name,
            revision = repository.Revision,
            files = files.Select(file => new { name = file.Name, sha256 = file.Sha256, url = AssetUrl(repository, file) }),
            defender_exit_code = 0,
            imported_utc = DateTimeOffset.UtcNow
        };
        await using (var manifest = File.Create(Path.Combine(staging, "source.json")))
        {
            await JsonSerializer.SerializeAsync(manifest, source, cancellationToken: cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        Directory.Move(staging, target);
        return CreateResult(target, model.Name, projector?.Name, false);
    }

    private static ModelImport CreateResult(string directory, string model, string? projector, bool reused) =>
        new(Path.Combine(directory, model), projector is null ? "" : Path.Combine(directory, projector), reused);

    private static string AssetUrl(ModelRepository repository, ModelAsset file) =>
        $"https://huggingface.co/{repository.Name}/resolve/{repository.Revision}/{Uri.EscapeDataString(file.Name)}";

    private static string CreateLocalDirectory(string root, string name)
    {
        string directory = Path.Combine(root, name);
        var info = Directory.CreateDirectory(directory);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Move the {name} folder onto the portable drive before importing models.");
        return directory;
    }

    private static async Task<bool> CheckHashAsync(string path, string sha256, CancellationToken cancellationToken)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken))
            .Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string?> FindVerifiedCopyAsync(
        string models, ModelRepository repository, ModelAsset[] files, CancellationToken cancellationToken)
    {
        string prefix = repository.Name.Replace("/", "--", StringComparison.Ordinal) + "-model-";
        foreach (var folder in Directory.EnumerateDirectories(models))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Path.GetFileName(folder).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                continue;
            try
            {
                await using var manifest = File.OpenRead(Path.Combine(folder, "source.json"));
                using var document = await JsonDocument.ParseAsync(manifest, cancellationToken: cancellationToken);
                if (!MatchesSource(document.RootElement, repository, files))
                    continue;

                bool matches = true;
                foreach (var file in files)
                {
                    string candidate = Path.Combine(folder, file.Name);
                    if (!File.Exists(candidate) || (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0 ||
                        (file.Bytes > 0 && new FileInfo(candidate).Length != file.Bytes))
                    {
                        matches = false;
                        break;
                    }
                    if (!await CheckHashAsync(candidate, file.Sha256, cancellationToken))
                    {
                        matches = false;
                        break;
                    }
                }
                if (matches)
                    return folder;
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or
                                           InvalidOperationException or KeyNotFoundException or FormatException)
            {
                // Only an intact verified import can be reused.
            }
        }
        return null;
    }

    private static bool MatchesSource(JsonElement manifest, ModelRepository repository, ModelAsset[] files) =>
        string.Equals(manifest.GetProperty("repository").GetString(), repository.Name, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(manifest.GetProperty("revision").GetString(), repository.Revision, StringComparison.OrdinalIgnoreCase) &&
        manifest.GetProperty("defender_exit_code").GetInt32() == 0 &&
        files.All(file => manifest.GetProperty("files").EnumerateArray().Any(value =>
            string.Equals(value.GetProperty("name").GetString(), file.Name, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(value.GetProperty("sha256").GetString(), file.Sha256, StringComparison.OrdinalIgnoreCase)));

}
