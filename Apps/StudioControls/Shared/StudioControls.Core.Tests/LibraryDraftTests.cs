using VibeKit.StudioControls.Core;

internal static class LibraryDraftTests
{
    public static Task Edits()
    {
        var original = WorkflowLibrary.Create("Show");
        var project = original.Projects[0];
        var source = project.Workflows[0] with
        {
            TargetSeconds = null,
            Steps = [new(WorkflowLibrary.NewId(), "Intro", 15, "Opening", "fade")]
        };
        original = original with { Projects = [project with { Workflows = [source] }] };
        var draft = LibraryDraft.Open(original);
        Rejected(() => draft.Apply(new(LibraryEditKind.RemoveWorkflow, source.Id)));
        Rejected(() => draft.Apply(new(LibraryEditKind.RemoveProject, project.Id)));

        var copied = draft.Apply(new(LibraryEditKind.DuplicateWorkflow, source.Id, "Alternate"));
        var step = copied.Workflow.Steps[0];
        if (draft.Library.Projects[0].Workflows.Length != 1 || copied.Workflow.Id == source.Id ||
            step.Id == source.Steps[0].Id || step with { Id = source.Steps[0].Id } != source.Steps[0] ||
            copied.Workflow.TargetSeconds is not null) throw new Exception("Copy changed the source draft or lost step settings.");

        var projectCopy = copied.Apply(new(LibraryEditKind.DuplicateProject, project.Id, "RAM demo"));
        if (projectCopy.Project.Id == project.Id || projectCopy.Project.Name != "RAM demo" ||
            projectCopy.Workflow.Name != copied.Workflow.Name || projectCopy.Project.Workflows.Length != 2 ||
            projectCopy.Library.Projects[0] != copied.Project)
            throw new Exception("Project copy did not preserve the workflows, selection and original project.");
        foreach (var (before, after) in copied.Project.Workflows.Zip(projectCopy.Project.Workflows))
        {
            if (before.Id == after.Id || before.Steps[0].Id == after.Steps[0].Id ||
                before.Steps[0] != after.Steps[0] with { Id = before.Steps[0].Id } ||
                before.TargetSeconds != after.TargetSeconds)
                throw new Exception("Project copy did not assign independent IDs or preserve step settings.");
        }

        var renamed = copied.Apply(new(LibraryEditKind.RenameWorkflow, copied.WorkflowId, "Short", true, 60));
        if (renamed.Workflow.Name != "Short" || renamed.Workflow.TargetSeconds != 60)
            throw new Exception("Rename and target updates must form one edit.");
        var deleted = renamed.Apply(new(LibraryEditKind.RemoveWorkflow, renamed.WorkflowId));
        var added = deleted.Apply(new(LibraryEditKind.CreateProject, Name: "Next"));
        if (deleted.WorkflowId != source.Id || added.Project.Name != "Next" || added.Workflow.TargetSeconds != 180)
            throw new Exception("The draft did not select the surviving workflow or seed the new project.");
        var returned = added.Apply(new(LibraryEditKind.RemoveProject, added.Project.Id));
        if (returned.Project.Id != project.Id || returned.WorkflowId != source.Id)
            throw new Exception("Removing the selected project should select its neighbor.");
        return Task.CompletedTask;
    }

    private static void Rejected(Func<LibraryDraft> edit)
    {
        try { edit(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("An edit removed the last item.");
    }
}
