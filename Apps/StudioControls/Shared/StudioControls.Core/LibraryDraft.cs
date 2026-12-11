namespace VibeKit.StudioControls.Core;

public enum LibraryEditKind
{
    SelectProject, CreateProject, RenameProject, RemoveProject,
    CreateWorkflow, RenameWorkflow, DuplicateWorkflow, RemoveWorkflow, DuplicateProject
}

public sealed record LibraryEdit(LibraryEditKind Kind, string? Id = null, string? Name = null,
    bool SetTarget = false, int? TargetSeconds = null);

/// <summary>A library edit chooses the next selection and creates a new document. Saving is a separate decision.</summary>
public sealed record LibraryDraft(WorkflowLibrary Library, string WorkflowId)
{
    public WorkflowProject Project => Library.Projects.First(p => p.Id == Library.ActiveProjectId);
    public Workflow Workflow => Project.Workflows.First(w => w.Id == WorkflowId);
    public bool CanRemoveProject => Library.Projects.Length > 1;
    public bool CanRemoveWorkflow => Project.Workflows.Length > 1;

    public static LibraryDraft Open(WorkflowLibrary library, string? workflowId = null)
    {
        var project = library.Projects.First(p => p.Id == library.ActiveProjectId);
        var workflow = project.ResolveWorkflow(workflowId);
        return new(library, workflow.Id);
    }

    public LibraryDraft Apply(LibraryEdit edit)
    {
        if (edit.Kind is LibraryEditKind.CreateProject or LibraryEditKind.RenameProject or LibraryEditKind.DuplicateProject or
            LibraryEditKind.CreateWorkflow or LibraryEditKind.RenameWorkflow or LibraryEditKind.DuplicateWorkflow)
            WorkflowLibrary.CheckName(edit.Name!);
        if (edit.SetTarget && edit.TargetSeconds is { } target) WorkflowLibrary.CheckSeconds(target);

        var result = edit.Kind switch
        {
            LibraryEditKind.SelectProject => SelectProject(Find(Library.Projects, p => p.Id == edit.Id)),
            LibraryEditKind.CreateProject => CreateProject(edit.Name!),
            LibraryEditKind.DuplicateProject => DuplicateProject(edit),
            LibraryEditKind.RenameProject => ReplaceProject(Find(Library.Projects, p => p.Id == edit.Id) with { Name = edit.Name! }),
            LibraryEditKind.RemoveProject => RemoveProject(edit.Id),
            LibraryEditKind.CreateWorkflow => AddWorkflow(WorkflowLibrary.EmptyWorkflow(edit.Name!, edit.SetTarget ? edit.TargetSeconds : 180)),
            LibraryEditKind.DuplicateWorkflow => DuplicateWorkflow(edit),
            LibraryEditKind.RenameWorkflow => RenameWorkflow(edit),
            LibraryEditKind.RemoveWorkflow => RemoveWorkflow(edit.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(edit))
        };
        result.Library.Validate();
        return result;
    }

    private static T Find<T>(T[] items, Predicate<T> match) where T : class =>
        Array.Find(items, match) ?? throw new ArgumentException("The selected library item no longer exists.");

    private LibraryDraft SelectProject(WorkflowProject project) =>
        new(Library with { ActiveProjectId = project.Id }, project.ResolveWorkflow().Id);

    private LibraryDraft CreateProject(string name)
    {
        var first = WorkflowLibrary.EmptyWorkflow("Workflow 1");
        var project = new WorkflowProject(WorkflowLibrary.NewId(), name, [first]);
        return new(Library with { Projects = [..Library.Projects, project], ActiveProjectId = project.Id }, first.Id);
    }

    private LibraryDraft DuplicateProject(LibraryEdit edit)
    {
        var source = Find(Library.Projects, p => p.Id == edit.Id);
        var selected = source.ResolveWorkflow(source.Id == Project.Id ? WorkflowId : null);
        var workflows = source.Workflows.Select(CopyWorkflow).ToArray();
        var workflowId = workflows[Array.IndexOf(source.Workflows, selected)].Id;
        var project = new WorkflowProject(WorkflowLibrary.NewId(), edit.Name!, workflows, workflowId);
        return new(Library with { Projects = [..Library.Projects, project], ActiveProjectId = project.Id }, workflowId);
    }

    private LibraryDraft ReplaceProject(WorkflowProject project) => this with
    {
        Library = Library with { Projects = Library.Projects.Select(p => p.Id == project.Id ? project : p).ToArray() }
    };

    private LibraryDraft RemoveProject(string? id)
    {
        if (!CanRemoveProject) throw new InvalidOperationException("Keep at least one project.");
        var project = Find(Library.Projects, p => p.Id == id);
        int index = Array.IndexOf(Library.Projects, project);
        var remaining = Library.Projects.Where(p => p.Id != id).ToArray();
        var updated = this with { Library = Library with { Projects = remaining } };
        return id == Library.ActiveProjectId ? updated.SelectProject(remaining[Math.Min(index, remaining.Length - 1)]) : updated;
    }

    private LibraryDraft AddWorkflow(Workflow workflow) =>
        ReplaceProject(Project with { Workflows = [..Project.Workflows, workflow] }) with { WorkflowId = workflow.Id };

    private LibraryDraft DuplicateWorkflow(LibraryEdit edit)
    {
        var source = Find(Project.Workflows, w => w.Id == edit.Id);
        return AddWorkflow(CopyWorkflow(source) with { Name = edit.Name!,
            TargetSeconds = edit.SetTarget ? edit.TargetSeconds : source.TargetSeconds });
    }

    private static Workflow CopyWorkflow(Workflow source) => source with
    {
        Id = WorkflowLibrary.NewId(),
        Steps = source.Steps.Select(step => step with { Id = WorkflowLibrary.NewId() }).ToArray()
    };

    private LibraryDraft RenameWorkflow(LibraryEdit edit)
    {
        var source = Find(Project.Workflows, w => w.Id == edit.Id);
        var updated = source with { Name = edit.Name!, TargetSeconds = edit.SetTarget ? edit.TargetSeconds : source.TargetSeconds };
        return ReplaceProject(Project with { Workflows = Project.Workflows.Select(w => w.Id == source.Id ? updated : w).ToArray() });
    }

    private LibraryDraft RemoveWorkflow(string? id)
    {
        if (!CanRemoveWorkflow) throw new InvalidOperationException("Keep at least one workflow in this project.");
        var source = Find(Project.Workflows, w => w.Id == id);
        int index = Array.IndexOf(Project.Workflows, source);
        var remaining = Project.Workflows.Where(w => w.Id != id).ToArray();
        var updated = ReplaceProject(Project with
        {
            Workflows = remaining,
            PreferredWorkflowId = Project.PreferredWorkflowId == id ? null : Project.PreferredWorkflowId
        });
        return id == WorkflowId ? updated with { WorkflowId = remaining[Math.Min(index, remaining.Length - 1)].Id } : updated;
    }
}
