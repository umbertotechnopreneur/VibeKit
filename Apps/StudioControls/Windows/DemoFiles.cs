using System.Security.Cryptography;
using System.Text.Json;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

internal sealed record ImportedDemo(WorkflowLibrary Library, string WorkflowId, ProjectSettings Settings);

internal static class DemoFiles
{
    private static string Root => LocalSettings.DirectoryPath;
    internal static string LibraryPath => Path.Combine(Root, "workflows.json");
    private static string Journal => Path.Combine(Root, ".demo-import");
    private static string Receipt => Path.Combine(Journal, "pending.json");
    private sealed record Pending(string ProjectId, string LibraryHash, bool IdenticalLibrary);
    private static IEnumerable<string> ArtworkFiles => StudioCatalog.Default.CardSources.Select(c => c.FileName)
        .Append("Project-logo.png").Append("project.json");

    internal static string AssetsDirectory(string projectId) => projectId == WorkflowLibrary.DefaultProjectId
        ? LocalSettings.AssetsPath : Path.Combine(Root, "Projects", projectId, "Cards");

    internal static ProjectSettings ReadSettings(WorkflowProject project)
    {
        string path = Path.Combine(AssetsDirectory(project.Id), "project.json");
        return File.Exists(path) ? SettingsStore.Load<ProjectSettings>(path) : new() { Name = project.Name };
    }

    private static byte[] ReadFile(string path, int limit)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > limit) throw new InvalidDataException("File exceeds the size limit.");
        byte[] data = new byte[checked((int)stream.Length)];
        stream.ReadExactly(data);
        return data;
    }

    internal static void Export(string path, WorkflowProject project, Workflow workflow, ProjectSettings settings, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        if (Path.GetExtension(path).ToLowerInvariant() != ".json" || path.StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a JSON file outside the Studio Controls settings directory.");
        CardRenderer.ValidateProjectLogo(settings.Logo, AssetsDirectory(project.Id));
        DemoLogo? logo = string.IsNullOrWhiteSpace(settings.Logo) ? null : DemoLogo.FromBytes(ReadFile(
            Path.Combine(AssetsDirectory(project.Id), settings.Logo), DemoLogo.MaxLogoBytes));
        byte[] bytes = DemoPackage.Create(project, workflow, settings, logo).Serialize();
        token.ThrowIfCancellationRequested();
        LocalSettings.WriteAtomic(path, bytes);
    }

    internal static async Task<ImportedDemo> ImportAsync(string path, WorkflowLibrary library, CancellationToken token)
    {
        var package = DemoPackage.Parse(ReadFile(path, DemoPackage.MaxPackageBytes));
        using var writer = LockImports();
        RecoverLocked();
        var existing = library.Projects.SingleOrDefault(p => p.Id == package.Project.Id);
        var merged = package.MergeInto(library, existing is null ? null : ReadSettings(existing));
        byte[] next = JsonSerializer.SerializeToUtf8Bytes(merged, SettingsStore.JsonOptions);
        if (next.Length > SettingsStore.MaximumFileBytes) throw new InvalidDataException("The merged workflow library is too large.");
        Directory.CreateDirectory(Journal);
        try
        {
            string staged = Path.Combine(Journal, "new"), backup = Path.Combine(Journal, "previous");
            Directory.CreateDirectory(backup);
            string logo = "";
            if (package.Logo is { } image)
            {
                logo = Path.Combine(Journal, "logo" + image.Extension);
                LocalSettings.WriteAtomic(logo, image.Data);
            }
            var settings = CardRenderer.Prepare(package.ToProjectSettings(logo), token, staged, previewWorkflow: package.Workflow);
            string assets = AssetsDirectory(package.Project.Id);
            CardRenderer.EnsureAssets(token, assets);
            foreach (string name in ArtworkFiles)
                if (File.Exists(Path.Combine(assets, name))) File.Copy(Path.Combine(assets, name), Path.Combine(backup, name));
            string hash = Convert.ToHexString(SHA256.HashData(next));
            var pending = new Pending(package.Project.Id, hash, LibraryHash() == hash);
            LocalSettings.WriteAtomic(Receipt, JsonSerializer.SerializeToUtf8Bytes(pending));
            foreach (string name in ArtworkFiles)
            {
                token.ThrowIfCancellationRequested();
                string source = Path.Combine(staged, name);
                if (File.Exists(source)) File.Move(source, Path.Combine(assets, name), overwrite: true);
                else if (name == "Project-logo.png") File.Delete(Path.Combine(assets, name));
            }
            await merged.SaveAsync(LibraryPath, token).ConfigureAwait(false);
            File.Delete(Receipt);
            return new(merged, package.Workflow.Id, settings);
        }
        finally { RecoverLocked(); }
    }

    private static string? LibraryHash() => File.Exists(LibraryPath)
        ? Convert.ToHexString(SHA256.HashData(ReadFile(LibraryPath, SettingsStore.MaximumFileBytes))) : null;

    // The library rename is the commit point. Restore a partially promoted set of
    // cards if the optimistic library write lost a race or the process was stopped.
    internal static void RecoverPendingImport()
    {
        if (!Directory.Exists(Journal)) return;
        using var writer = LockImports();
        RecoverLocked();
    }

    private static FileStream LockImports()
    {
        Directory.CreateDirectory(Root);
        return new FileStream(Path.Combine(Root, ".demo-import.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    private static void RecoverLocked()
    {
        if (!Directory.Exists(Journal)) return;
        if (File.Exists(Receipt))
        {
            var pending = JsonSerializer.Deserialize<Pending>(ReadFile(Receipt, 2048))
                ?? throw new InvalidDataException("Invalid pending demo import.");
            if (!Guid.TryParseExact(pending.ProjectId, "D", out var id) || id.ToString("D") != pending.ProjectId)
                throw new InvalidDataException("Invalid project in pending demo import.");
            if (pending.IdenticalLibrary || LibraryHash() != pending.LibraryHash)
            {
                foreach (string name in ArtworkFiles)
                {
                    string previous = Path.Combine(Journal, "previous", name);
                    string target = Path.Combine(AssetsDirectory(pending.ProjectId), name);
                    if (File.Exists(previous)) LocalSettings.WriteAtomic(target, File.ReadAllBytes(previous));
                    else File.Delete(target);
                }
            }
            File.Delete(Receipt);
        }
        Directory.Delete(Journal, recursive: true);
    }
}
