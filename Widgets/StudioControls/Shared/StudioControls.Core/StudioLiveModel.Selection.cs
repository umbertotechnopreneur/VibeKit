namespace VibeKit.StudioControls.Core;

public sealed partial class StudioLiveModel
{
    private string? selectedWorkflowId;
    public WorkflowProject? ActiveProject => Library is { } library
        ? library.Projects.FirstOrDefault(project => project.Id == library.ActiveProjectId) : null;

    public Workflow? ActiveWorkflow => ActiveProject is { } project
        ? project.Workflows.FirstOrDefault(flow => flow.Id == selectedWorkflowId) ?? project.Workflows.FirstOrDefault() : null;

    public Workflow? SelectWorkflow(string? id)
    {
        if (id is not null && ActiveProject?.Workflows.Any(flow => flow.Id == id) != true)
            throw new ArgumentException("Unknown workflow in the active project.", nameof(id));
        selectedWorkflowId = id;
        return ActiveWorkflow;
    }
}
