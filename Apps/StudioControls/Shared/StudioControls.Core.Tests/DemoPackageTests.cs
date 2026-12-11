using System.Text;
using System.Text.Json.Nodes;
using VibeKit.StudioControls.Core;

internal static class DemoPackageTests
{
    private static WorkflowStep Step(string scene) => new(WorkflowLibrary.NewId(), scene, 20);

    private static Workflow Sample() => new(WorkflowLibrary.NewId(), "Timed demo", 300,
        [Step("Chapter"), Step("Comparison A-B") with { Cards = new("Own title", "", "A", "B"), Transition = "cut" },
         Step("Chapter") with { Cards = new("", "intentional empty title", "", "") }]);

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    public static Task RoundTrip()
    {
        var selected = Sample();
        var sibling = Sample();
        var original = WorkflowLibrary.Create("Existing");
        var other = original.Projects[0];
        var project = new WorkflowProject(WorkflowLibrary.NewId(), "Library name", [sibling, selected]);
        var library = original with { Projects = [other, project] };
        byte[] image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
        var profile = new ProjectSettings
        {
            Name = "Card title", Chapter = "Previous title", CompareB = "Dopo", SoundEnabled = false, SoundVolume = 32.5,
            VibeWare = true, Logo = @"C:\local-only\private.png", Links = ["example.test/demo"], IntroLanguageNotice = true
        };
        var package = DemoPackage.Create(project, selected, profile, DemoLogo.FromBytes(image));
        byte[] bytes = package.Serialize();
        var imported = DemoPackage.Parse(bytes);
        Require(bytes.SequenceEqual(imported.Serialize()), "Round trip changed the package.");
        var document = JsonNode.Parse(bytes)!.AsObject();
        Require(!document["project"]!.AsObject().ContainsKey("chapter") && !Encoding.UTF8.GetString(bytes).Contains("local-only"),
            "Package leaked a global chapter or a local path.");
        Require(imported.Project.Name == project.Name && imported.Project.Title == profile.Name, "Lost project or card title.");
        Require(imported.Logo!.Data.SequenceEqual(image) && imported.Logo.Extension == ".png", "Lost embedded logo.");
        Require(imported.Workflow.Steps[0].Cards == WorkflowStepCards.FromProject(profile), "Missing legacy captions.");
        Require(imported.Workflow.Steps[1].Cards == selected.Steps[1].Cards && imported.Workflow.Steps[2].Cards!.Chapter == "",
            "Overwrote per-step captions.");
        var merged = imported.MergeInto(library, profile);
        Require(merged.ActiveProjectId == project.Id && merged.Projects.Length == 2 && merged.Projects[0] == other,
            "Incorrect active project or unrelated project altered.");
        var flows = merged.Projects[1].Workflows;
        Require(flows.Length == 2 && flows[1] == imported.Workflow && flows[0].Id == sibling.Id &&
            flows[0].Steps[0].Cards == WorkflowStepCards.FromProject(profile), "Lost sibling or its legacy captions.");
        var live = new StudioLiveModel();
        live.SetLibrary(merged);
        Require(live.ActiveWorkflow?.Id == selected.Id && LibraryDraft.Open(merged).WorkflowId == selected.Id &&
            live.SelectWorkflow(sibling.Id)?.Id == sibling.Id, "Wrong initial or explicit workflow selection.");
        var removed = LibraryDraft.Open(merged).Apply(new(LibraryEditKind.RemoveWorkflow, selected.Id));
        Require(removed.Project.PreferredWorkflowId is null && removed.WorkflowId == sibling.Id,
            "Removing imported workflow left a stale selection.");
        Require(imported.MergeInto(merged, profile).Projects[1].Workflows.Length == 2, "Import created duplicates.");
        var fresh = imported.MergeInto(original);
        Require(fresh.Projects[1].Workflows.Length == 1 && fresh.Projects[1].Workflows[0].Id == selected.Id,
            "Export included unrelated workflow.");
        var newFlow = imported with { Workflow = imported.Workflow with { Id = WorkflowLibrary.NewId() } };
        Require(newFlow.MergeInto(merged, profile).Projects[1].Workflows[2] == newFlow.Workflow, "Lost new workflow.");
        var restoredProfile = imported.ToProjectSettings("restored.png");
        Require(restoredProfile.Logo == "restored.png" && restoredProfile.VibeWare && !restoredProfile.SoundEnabled &&
            restoredProfile.SoundVolume == 32.5 && restoredProfile.IntroLanguageNotice &&
            restoredProfile.Links.SequenceEqual(profile.Links), "Lost project settings.");
        Require(imported.Workflow.Steps[1].Cards!.ApplyTo(restoredProfile).CompareB == "B", "Wrong renderer captions.");
        return Task.CompletedTask;
    }

    public static Task InvalidInput()
    {
        var flow = Sample();
        var project = new WorkflowProject(WorkflowLibrary.NewId(), "Project", [flow]);
        byte[] valid = DemoPackage.Create(project, flow, new()).Serialize();
        Require(!JsonNode.Parse(valid)!["project"]!.AsObject().ContainsKey("introLanguageNotice") &&
            !DemoPackage.Parse(valid).ToProjectSettings().IntroLanguageNotice, "Old demo packages must leave the notice off.");
        foreach (Action<JsonNode> edit in new Action<JsonNode>[]
        {
            doc => doc["version"] = 2,
            doc => doc["project"]!["id"] = "../outside",
            doc => doc["project"]!["logo"] = "../outside.png",
            doc => doc["project"]!.AsObject().Remove("soundVolume"),
            doc => doc["workflow"]!["steps"]![0]!["cards"] = null,
            doc => doc["workflow"]!["steps"]![1]!["id"] = doc["workflow"]!["steps"]![0]!["id"]!.DeepClone(),
            doc => doc["workflow"]!["steps"]![0]!["scene"] = "Unknown scene",
            doc => doc["workflow"]!["steps"]![0]!["cards"]!["compareA"] = new string('A', 61),
            doc => doc["logo"] = JsonNode.Parse("""{"extension":"../asset.png","data":"Qk0="}""")
        })
        {
            var modified = JsonNode.Parse(valid)!;
            edit(modified);
            ExpectInvalid(Encoding.UTF8.GetBytes(modified.ToJsonString()));
        }
        ExpectInvalid(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(valid).Replace("\"version\": 1", "\"version\": 1, \"version\": 1")));
        return Task.CompletedTask;
    }

    private static void ExpectInvalid(byte[] input)
    {
        try { DemoPackage.Parse(input); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Accepted invalid demo.");
    }
}
