using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private async Task ManageLibraryAsync()
    {
        if (workflowLibrary is not { } library || CurrentWorkflow is not { } flow) return;
        var manager = new LibraryDialog(this, library, flow);
        while (!closed)
        {
            var result = await ShowModalAsync(manager.Dialog);
            if (closed) return;
            if (manager.DuplicateRequested)
            {
                manager.DuplicateRequested = false;
                try
                {
                    if (await DuplicateProjectAsync(manager.Selection, manager.ProjectValues()))
                        return;
                }
                catch (OperationCanceledException) when (closed) { return; }
                catch (Exception error)
                {
                    Diagnostics.Record("library.duplicate", error);
                    manager.Error.Text = localization.Text(error.Message);
                }
                continue;
            }
            if (manager.ImportRequested)
            {
                manager.ImportRequested = false;
                try
                {
                    var path = await PickDemoPathAsync(import: true);
                    if (path is null || closed || !await CanLeaveProjectAsync()) continue;
                    var imported = await ImportDemoAsync(path, allowDiscard: true, fromLibrary: true);
                    if (closed || workflowLibrary is not { } updated || CurrentWorkflow is not { } selected) return;
                    library = updated;
                    manager = new LibraryDialog(this, library, selected);
                    manager.Error.Text = imported.Message;
                    await manager.CheckAssetsAsync(imported.Message);
                }
                catch (OperationCanceledException) when (closed) { return; }
                catch (Exception error)
                {
                    Diagnostics.Record("library.import", error);
                    manager.Error.Text = localization.Text(error.Message);
                }
                continue;
            }
            if (result != ContentDialogResult.Primary) return;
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
        private readonly ContentControl choices = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        private readonly Button removeProject;
        private readonly Button removeWorkflow;
        private bool rebuilding;
        private bool busy;
        private bool hasEdits;
        private LibraryDraft edit;

        public StudioDialog Dialog { get; }
        public TextBlock Error { get; } = Text("");
        public bool ImportRequested { get; set; }
        public bool DuplicateRequested { get; set; }
        public LibraryDraft Selection => edit;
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
                MaxHeight = Math.Max(210, window.root.ActualHeight - 215), VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                "Open", preferredWidth: 720, preferredHeight: 600);
            Dialog.Closing += (_, args) => args.Cancel = busy && !window.closed;
            projects.Children.Add(FieldLabel(projectList, T("Projects"), T("Choose the project whose workflows you want to see. Open switches to the selected project and workflow.")));
            var transfer = new ActionStrip();
            var import = new Button { Content = T("Import project") };
            Help(import, T("Open a project file and add its workflow to the library."));
            AutomationProperties.SetAutomationId(import, "LibraryImportProject");
            import.Click += (_, _) => RequestImport();
            transfer.Children.Add(import);
            var export = new Button { Content = T("Export project") };
            Help(export, T(ActionDescriptions["Export demo"]));
            AutomationProperties.SetAutomationId(export, "LibraryExportProject");
            export.Click += async (_, _) => await ExportProjectAsync();
            transfer.Children.Add(export);
            projects.Children.Add(transfer);
            projects.Children.Add(projectList);
            var projectButtons = new ActionStrip();
            projectButtons.Children.Add(Command("New project", () => EditName("New project", "",
                name => Apply(new(LibraryEditKind.CreateProject, Name: name)))));
            projectButtons.Children.Add(Command("Edit project", () => EditName("Edit project", Project.Name,
                name => Apply(new(LibraryEditKind.RenameProject, Project.Id, name))), icon: "\uE70F"));
            projectButtons.Children.Add(Command("Duplicate project", RequestDuplicate));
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
            var check = new Button { Content = T("Check workflow assets") };
            AutomationProperties.SetAutomationId(check, "LibraryCheckWorkflowAssets");
            check.Click += async (_, _) => await RunActionAsync(() => CheckAssetsAsync());
            workflows.Children.Add(check);

            choices.Content = ResponsiveColumns(560, Card(projects), Card(workflows));
            body.Children.Add(choices);
            body.Children.Add(form);
            body.Children.Add(Error);
            AutomationProperties.SetLiveSetting(Error, AutomationLiveSetting.Polite);
            projectList.SelectionChanged += (_, _) =>
            {
                if (rebuilding || projectList.SelectedIndex < 0) return;
                var selected = Draft.Projects[projectList.SelectedIndex];
                Apply(new(LibraryEditKind.SelectProject, selected.Id));
                Error.Text = "";
                Refresh();
            };
            workflowList.SelectionChanged += (_, _) =>
            {
                if (!rebuilding && workflowList.SelectedIndex >= 0)
                {
                    edit = edit with { WorkflowId = Project.Workflows[workflowList.SelectedIndex].Id };
                    Error.Text = "";
                }
            };
            Refresh();
        }

        private void Apply(LibraryEdit action) => edit = edit.Apply(action);

        private string T(string key) => window.localization.Text(key);

        public ProjectSettings ProjectValues() => Project.Id == window.CurrentProject?.Id && window.ProjectFormDirty
            ? window.ReadProject() : DemoFiles.ReadSettings(Project);

        private void RequestDuplicate()
        {
            if (hasEdits)
            {
                Error.Text = T("Save your library changes before duplicating a project.");
                return;
            }
            DuplicateRequested = true;
            Dialog.Hide();
        }

        private void RequestImport()
        {
            if (hasEdits)
            {
                Error.Text = T("Save your library changes before importing a project.");
                return;
            }
            if (!window.CanImportProject(fromLibrary: true))
            {
                Error.Text = T("Finish the current operation or recording before importing a demo.");
                return;
            }
            ImportRequested = true;
            Dialog.Hide();
        }

        private Task ExportProjectAsync() => RunActionAsync(async () =>
        {
            var path = await window.PickDemoPathAsync(import: false);
            if (path is null || window.closed) return;
            var project = Project;
            var workflow = Workflow;
            var settings = ProjectValues();
            await Task.Run(() => DemoFiles.Export(path, project, workflow, settings, window.lifetime.Token), window.lifetime.Token);
            await CheckAssetsAsync(T("Project exported."), settings);
        });

        public async Task CheckAssetsAsync(string? precedingStatus = null, ProjectSettings? settings = null)
        {
            if (window.closed) return;
            string Status(string message) => precedingStatus is null ? message : precedingStatus + "\n" + message;
            Error.Text = Status(T("Checking workflow assets…"));
            try
            {
                var workflow = Workflow;
                string directory = DemoFiles.AssetsDirectory(Project.Id);
                string logoPath = (settings ?? ProjectValues()).Logo;
                await Task.Run(() => CardRenderer.ValidateProjectLogo(logoPath, directory), window.lifetime.Token);
                if (window.service is not { } connected || window.state?.ConnectionAvailable != true)
                {
                    Error.Text = Status(T("Connect to OBS to check the workflow’s scene assets."));
                    return;
                }
                await window.obsGate.WaitAsync(window.lifetime.Token);
                IReadOnlyList<(string Scene, string? Source)> issues;
                try
                {
                    if (window.service != connected)
                    {
                        Error.Text = Status(T("Connect to OBS to check the workflow’s scene assets."));
                        return;
                    }
                    issues = await connected.CheckWorkflowAssetsAsync(workflow, window.lifetime.Token);
                }
                finally { window.obsGate.Release(); }
                Error.Text = Status(issues.Count == 0 ? T("OBS scene assets checked.")
                    : string.Join("\n", issues.Select(issue => issue.Source is null
                        ? string.Format(T("Missing OBS scene: {0}"), issue.Scene)
                        : string.Format(T("Missing or unreadable asset: {0} · {1}"), issue.Scene, issue.Source))));
            }
            catch (OperationCanceledException) when (window.closed) { }
            catch (Exception error)
            {
                Diagnostics.Record("library.assets", error);
                Error.Text = Status(T("Could not check workflow assets.") + " " + T(error.Message));
            }
        }

        private async Task RunActionAsync(Func<Task> action)
        {
            if (busy) return;
            busy = true;
            choices.IsEnabled = Dialog.IsPrimaryButtonEnabled = false;
            Error.Text = "";
            try { await action(); }
            catch (OperationCanceledException) when (window.closed) { }
            catch (Exception error)
            {
                Diagnostics.Record("library.action", error);
                Error.Text = T(error.Message);
            }
            finally
            {
                busy = false;
                choices.IsEnabled = Dialog.IsPrimaryButtonEnabled = true;
                if (!window.closed && Error.Text.Length > 0) Error.StartBringIntoView();
            }
        }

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
                hasEdits = true;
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
