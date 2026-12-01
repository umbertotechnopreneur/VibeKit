using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private async Task ManageLibraryAsync()
    {
        if (workflowLibrary is not { } library || CurrentWorkflow is not { } flow) return;
        var manager = new LibraryDialog(this, library, flow);
        while (!closed && await manager.Dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            if (closed) return;
            if (manager.Draft.ActiveProjectId != library.ActiveProjectId && !await CanLeaveProjectAsync()) continue;
            var draft = manager.Draft;
            var project = draft.Projects.Single(item => item.Id == draft.ActiveProjectId);
            if (project.ResolveWorkflow().Id != manager.Workflow.Id)
                draft = ReplaceProject(draft, project with { PreferredWorkflowId = manager.Workflow.Id });
            if (!ReferenceEquals(draft, library))
            {
                if (!await CommitLibraryAsync(draft, manager.Workflow.Id))
                {
                    manager.Error.Text = workflowMessage.Text;
                    continue;
                }
            }
            else { liveModel.SelectWorkflow(manager.Workflow.Id); RefreshWorkflowEditor(); }
            break;
        }
    }

    // All list changes live in this draft until the user accepts the manager.
    private sealed class LibraryDialog
    {
        private readonly MainWindow window;
        private readonly ListView projectList = List();
        private readonly ListView workflowList = List();
        private readonly StackPanel projects = Column(8);
        private readonly StackPanel workflows = Column(8);
        private readonly StackPanel form = Column(8);
        private readonly Grid choices;
        private readonly Button removeProject;
        private readonly Button removeWorkflow;
        private bool rebuilding;
        private LibraryDraft edit;

        public ContentDialog Dialog { get; }
        public TextBlock Error { get; } = Text("");
        public WorkflowLibrary Draft => edit.Library;
        private WorkflowProject Project => edit.Project;
        public Workflow Workflow => edit.Workflow;

        private static ListView List() => new()
        {
            MaxHeight = 164, SelectionMode = ListViewSelectionMode.Single, SingleSelectionFollowsFocus = false
        };

        internal LibraryDialog(MainWindow window, WorkflowLibrary library, Workflow workflow)
        {
            this.window = window;
            edit = LibraryDraft.Open(library, workflow.Id);
            var body = Column(10);
            Dialog = window.Dialog("Library", new ScrollViewer { Content = body,
                MaxHeight = Math.Max(210, window.root.ActualHeight - 215), VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, "Open");
            projects.Children.Add(FieldLabel(projectList, T("Projects"), T("Choose the project whose workflows you want to see. Open switches to the selected project and workflow.")));
            projects.Children.Add(projectList);
            var projectButtons = new ActionStrip();
            projectButtons.Children.Add(Command("New project", () => EditName("New project", "",
                name => Apply(new(LibraryEditKind.CreateProject, Name: name)))));
            projectButtons.Children.Add(Command("Edit project", () => EditName("Edit project", Project.Name,
                name => Apply(new(LibraryEditKind.RenameProject, Project.Id, name))), icon: "\uE70F"));
            removeProject = Command("Remove project", () => ConfirmRemove("Remove this project and its workflows?", Project.Name,
                () => Apply(new(LibraryEditKind.RemoveProject, Project.Id))), icon: "\uE74D");
            projectButtons.Children.Add(removeProject);
            projects.Children.Add(projectButtons);

            workflows.Children.Add(FieldLabel(workflowList, T("Workflows"), T("Choose a sequence from this project. Open loads its steps into the workflow editor.")));
            workflows.Children.Add(workflowList);
            var workflowButtons = new ActionStrip();
            workflowButtons.Children.Add(Command("New workflow", () => EditName("New workflow", "",
                name => Apply(new(LibraryEditKind.CreateWorkflow, Name: name)))));
            workflowButtons.Children.Add(Command("Edit workflow", () => EditName("Edit workflow", Workflow.Name,
                name => Apply(new(LibraryEditKind.RenameWorkflow, Workflow.Id, name))), icon: "\uE70F"));
            workflowButtons.Children.Add(Command("Duplicate", () => EditName("Duplicate", Workflow.Name + " (2)",
                name => Apply(new(LibraryEditKind.DuplicateWorkflow, Workflow.Id, name))), icon: "\uE8C8"));
            removeWorkflow = Command("Remove workflow", () => ConfirmRemove("Remove this workflow?", Workflow.Name,
                () => Apply(new(LibraryEditKind.RemoveWorkflow, Workflow.Id))), icon: "\uE74D");
            workflowButtons.Children.Add(removeWorkflow);
            workflows.Children.Add(workflowButtons);

            choices = ResponsiveColumns(520, Card(projects), Card(workflows));
            body.Children.Add(choices);
            Dialog.MinWidth = Math.Min(720, Math.Max(280, window.root.ActualWidth - 56));
            body.Children.Add(form);
            body.Children.Add(Error);
            projectList.SelectionChanged += (_, _) =>
            {
                if (rebuilding || projectList.SelectedIndex < 0) return;
                var selected = Draft.Projects[projectList.SelectedIndex];
                Apply(new(LibraryEditKind.SelectProject, selected.Id));
                Refresh();
            };
            workflowList.SelectionChanged += (_, _) =>
            {
                if (!rebuilding && workflowList.SelectedIndex >= 0)
                    edit = edit with { WorkflowId = Project.Workflows[workflowList.SelectedIndex].Id };
            };
            Refresh();
        }

        private void Apply(LibraryEdit action) => edit = edit.Apply(action);

        private string T(string key) => window.localization.Text(key);

        private Button Command(string label, Action action, string? icon = null)
        {
            var button = new Button { Content = icon is null ? T(label) : new FontIcon { Glyph = icon, FontSize = 16 } };
            if (icon is not null)
            {
                AutomationProperties.SetName(button, T(label));
            }
            Help(button, T(ActionDescriptions[label]));
            button.Click += (_, _) => action();
            return button;
        }

        private void Refresh()
        {
            rebuilding = true;
            projectList.ItemsSource = Draft.Projects.Select(item => item.Name).ToArray();
            projectList.SelectedIndex = Array.IndexOf(Draft.Projects, Project);
            workflowList.ItemsSource = Project.Workflows.Select(item => item.Name).ToArray();
            workflowList.SelectedIndex = Array.IndexOf(Project.Workflows, Workflow);
            removeProject.IsEnabled = edit.CanRemoveProject;
            removeWorkflow.IsEnabled = edit.CanRemoveWorkflow;
            rebuilding = false;
        }

        private void EditName(string label, string initial, Action<string> commit)
        {
            var field = new TextBox { MaxLength = 100, Text = initial.Length <= 100 ? initial : initial[..100] };
            form.Children.Add(FieldLabel(field, T(label), T(ActionDescriptions[label])));
            form.Children.Add(field);
            var save = EditActions("Save", () => commit(field.Text.Trim()));
            field.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(field.Text);
            save.IsEnabled = !string.IsNullOrWhiteSpace(field.Text);
            field.Focus(FocusState.Programmatic);
            field.SelectAll();
        }

        private void ConfirmRemove(string question, string name, Action commit)
        {
            form.Children.Add(Heading(T(question)));
            form.Children.Add(Text(name));
            EditActions("Remove", commit);
        }

        private Button EditActions(string confirm, Action commit)
        {
            choices.Visibility = Visibility.Collapsed;
            Dialog.IsPrimaryButtonEnabled = false;
            Dialog.DefaultButton = ContentDialogButton.None;
            var row = Row();
            var accept = Command(confirm, () =>
            {
                commit();
                Dialog.PrimaryButtonText = T("Save changes");
                EndEdit();
            });
            row.Children.Add(accept);
            row.Children.Add(Command("Cancel", EndEdit));
            form.Children.Add(row);
            accept.StartBringIntoView();
            return accept;
        }

        private void EndEdit()
        {
            form.Children.Clear();
            choices.Visibility = Visibility.Visible;
            Dialog.IsPrimaryButtonEnabled = true;
            Dialog.DefaultButton = ContentDialogButton.Primary;
            Refresh();
        }
    }
}
