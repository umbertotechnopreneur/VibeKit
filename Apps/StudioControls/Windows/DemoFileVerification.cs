using System.Security.Cryptography;
using System.Text.Json;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

internal static class DemoFileVerification
{
    internal static async Task RunAsync(string temporary, string syntheticLogo)
    {
        string? previousDirectory = LocalSettings.VerificationDirectory;
        var token = CancellationToken.None;
        var flow = new Workflow(WorkflowLibrary.NewId(), "Second workflow", 300,
            [new(WorkflowLibrary.NewId(), "Chapter", 20, "Show the group", "fade"),
             new(WorkflowLibrary.NewId(), "Comparison A-B", 25, Cards: new("", "", "Snapshot A", "Snapshot B"))]);
        var sibling = new Workflow(WorkflowLibrary.NewId(), "Sibling", null, [new(WorkflowLibrary.NewId(), "Chapter", 30)]);
        var project = new WorkflowProject(WorkflowLibrary.NewId(), "Library title", [sibling, flow]);
        var sourceSettings = new ProjectSettings { Name = "Demo title", Logo = "saved-logo.png", Chapter = "Legacy heading" };
        string packagePath = Path.Combine(temporary, "export.demo.json");
        try
        {
            LocalSettings.VerificationDirectory = Path.Combine(temporary, "demo-source");
            string sourceAssets = DemoFiles.AssetsDirectory(project.Id);
            Directory.CreateDirectory(sourceAssets);
            File.Copy(syntheticLogo, Path.Combine(sourceAssets, sourceSettings.Logo));
            await SettingsStore.SaveAsync(Path.Combine(sourceAssets, "project.json"), sourceSettings, token);
            DemoFiles.Export(packagePath, project, flow, DemoFiles.ReadSettings(project), token);
            var package = DemoPackage.Parse(File.ReadAllBytes(packagePath));
            Require(package.Logo is { Extension: ".png" } && package.Logo.Data.SequenceEqual(File.ReadAllBytes(syntheticLogo)),
                "A saved relative project logo was not embedded.");

            LocalSettings.VerificationDirectory = Path.Combine(temporary, "demo-destination");
            var library = WorkflowLibrary.Load(DemoFiles.LibraryPath, "Unrelated");
            library = library with { Projects = [.. library.Projects, project with { Workflows = [sibling] }] };
            await library.SaveAsync(DemoFiles.LibraryPath, token);
            // This pre-existing project has no saved card metadata on the destination machine.
            var imported = await DemoFiles.ImportAsync(packagePath, library, token);
            var restored = WorkflowLibrary.Load(DemoFiles.LibraryPath, "");
            var selected = LibraryDraft.Open(restored);
            var saved = DemoFiles.ReadSettings(selected.Project);
            string assets = DemoFiles.AssetsDirectory(project.Id);
            Require(restored.Projects.Length == 2 && selected.Project.Workflows.Length == 2 &&
                selected.Workflow.Id == flow.Id && imported.WorkflowId == flow.Id, "Import lost selection or sibling workflows.");
            Require(selected.Workflow.Steps[0].Cards?.Chapter == sourceSettings.Chapter &&
                selected.Workflow.Steps[1].Cards?.CompareB == "Snapshot B" &&
                selected.Project.Workflows[0].Steps[0].Cards == WorkflowStepCards.FromProject(new()),
                "Import did not preserve legacy and per-step captions independently.");
            Require(saved.Name == sourceSettings.Name && saved.Logo == "Project-logo.png" &&
                File.Exists(Path.Combine(assets, saved.Logo)), "The imported logo or card metadata is missing.");
            string secondExport = Path.Combine(temporary, "re-export.demo.json");
            DemoFiles.Export(secondExport, selected.Project, selected.Workflow, saved, token);
            var exported = DemoPackage.Parse(File.ReadAllBytes(secondExport));
            Require(JsonSerializer.Serialize(exported.Workflow) == JsonSerializer.Serialize(package.Workflow) &&
                exported.Logo!.Data.SequenceEqual(File.ReadAllBytes(Path.Combine(assets, saved.Logo))),
                "Re-export did not use the imported workflow and its installed logo.");

            var cardHashes = StudioCatalog.Default.CardSources.Select(c => c.FileName).Append(saved.Logo).Append("project.json")
                .ToDictionary(name => name, name => Hash(Path.Combine(assets, name)));
            void VerifyOriginalFiles(string libraryHash)
            {
                Require(Hash(DemoFiles.LibraryPath) == libraryHash, "A failed import overwrote the workflow library.");
                Require(cardHashes.All(pair => Hash(Path.Combine(assets, pair.Key)) == pair.Value),
                    "A failed import overwrote card artwork, settings or logo.");
                Require(!Directory.Exists(Path.Combine(LocalSettings.DirectoryPath, ".demo-import")),
                    "A failed import left a transaction pending.");
            }
            string libraryBefore = Hash(DemoFiles.LibraryPath);
            string invalid = Path.Combine(temporary, "invalid.demo.json");
            File.WriteAllText(invalid, """{"version":0}""");
            try { await DemoFiles.ImportAsync(invalid, restored, token); throw new InvalidOperationException("Accepted invalid demo."); }
            catch (InvalidDataException) { }
            VerifyOriginalFiles(libraryBefore);

            // The app's in-memory revision becomes stale after another writer commits a different library.
            var otherWriter = WorkflowLibrary.Load(DemoFiles.LibraryPath, "");
            await (otherWriter with { ActiveProjectId = otherWriter.Projects[0].Id }).SaveAsync(DemoFiles.LibraryPath, token);
            string committed = Hash(DemoFiles.LibraryPath);
            var replacement = package with { Logo = null, Project = package.Project with { Title = "New artwork" } };
            string replacementPath = Path.Combine(temporary, "replacement.demo.json");
            File.WriteAllBytes(replacementPath, replacement.Serialize());
            try { await DemoFiles.ImportAsync(replacementPath, restored, token); throw new InvalidOperationException("Accepted stale writer."); }
            catch (IOException error) when (error.Message.Contains("changed on disk", StringComparison.OrdinalIgnoreCase)) { }
            VerifyOriginalFiles(committed);
        }
        finally { LocalSettings.VerificationDirectory = previousDirectory; }
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
