using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using VibeKit.StudioControls.Core;
using global::Windows.Storage.Pickers;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private readonly Button exportDemo = new() { Content = "Export demo" };
    private readonly Button importDemo = new() { Content = "Import and apply" };
    private readonly ContentControl projectForm = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private bool importingDemo;
    private bool ProjectFormDirty => displayedProjectBaseline != JsonSerializer.Serialize(ReadProject());
    private bool DemoAvailable => !closed && !rendering && !editingLibrary && !workflowDialogOpen &&
        !PlaybackActive && !sendingScene && recordingCue is null && timerEditor is null &&
        !stopPending && !connecting && !disconnecting && !commandBusy && !manualTakeoverPending;
    private bool CanImportDemo => DemoAvailable && state is not { ConnectionAvailable: true, IsRecording: true }
        and not { ConnectionAvailable: true, IsPaused: true };

    private FrameworkElement BuildDemoActions()
    {
        var actions = new ActionStrip();
        actions.Children.Add(apply);
        actions.Children.Add(exportDemo);
        actions.Children.Add(importDemo);
        ActionHelp(exportDemo, "Export demo");
        ActionHelp(importDemo, "Import and apply");
        AutomationProperties.SetAutomationId(exportDemo, "ExportDemo");
        AutomationProperties.SetAutomationId(importDemo, "ImportAndApplyDemo");
        exportDemo.Click += async (_, _) => await PickDemoAsync(import: false);
        importDemo.Click += async (_, _) => await PickDemoAsync(import: true);
        return actions;
    }

    private void UpdateDemoControls(bool editable)
    {
        exportDemo.IsEnabled = editable && DemoAvailable && CurrentWorkflow is not null;
        importDemo.IsEnabled = editable && CanImportDemo;
        projectForm.IsEnabled = !importingDemo;
    }

    private async Task PickDemoAsync(bool import)
    {
        if (!DemoAvailable || (import && !CanImportDemo)) return;
        try
        {
            string? path;
            workflowDialogOpen = true;
            UpdateWorkflowControls();
            try
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                if (import)
                {
                    var picker = new FileOpenPicker();
                    picker.FileTypeFilter.Add(".json");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                    path = (await picker.PickSingleFileAsync())?.Path;
                    if (path is null || closed || !await CanLeaveProjectAsync()) return;
                }
                else
                {
                    var picker = new FileSavePicker { SuggestedFileName = "studio-controls.demo" };
                    picker.FileTypeChoices.Add("JSON", new[] { ".json" });
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                    path = (await picker.PickSaveFileAsync())?.Path;
                }
            }
            finally
            {
                workflowDialogOpen = false;
                if (!closed) UpdateWorkflowControls();
            }
            if (closed || path is null) return;
            if (import) await ImportDemoAsync(path, allowDiscard: true);
            else await ExportDemoAsync(path);
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception error)
        {
            Diagnostics.Record(import ? "demo.import" : "demo.export", error);
            if (!closed) projectNotice.Text = localization.Text(error.Message);
        }
    }

    internal async Task<string> ExportDemoAsync(string path)
    {
        if (!DemoAvailable || CurrentProject is not { } project || CurrentWorkflow is not { } workflow)
            throw new InvalidOperationException(localization.Text("Finish the current operation before transferring a demo."));
        ProjectSettings values = !ProjectFormDirty && liveModel.Project is { } saved ? saved : ReadProject();
        rendering = true;
        UpdateWorkflowControls();
        try
        {
            await Task.Run(() => DemoFiles.Export(path, project, workflow, values, lifetime.Token), lifetime.Token);
            if (!closed) projectNotice.Text = "Demo exported.";
            return localization.Text("Demo exported.");
        }
        finally
        {
            rendering = false;
            if (!closed) UpdateWorkflowControls();
        }
    }

    internal Task<DemoCommandResult> ImportDemoAsync(string path) => ImportDemoAsync(path, allowDiscard: false);

    private async Task<DemoCommandResult> ImportDemoAsync(string path, bool allowDiscard)
    {
        if (!CanImportDemo || workflowLibrary is not { } library)
            throw new InvalidOperationException(localization.Text("Finish the current operation or recording before importing a demo."));
        if (!allowDiscard && ProjectFormDirty)
            throw new InvalidOperationException(localization.Text("Save your project changes before importing from the command line."));
        importingDemo = rendering = true;
        UpdateEnabled(state?.ConnectionAvailable == true);
        try
        {
            if (service is { } peer && state?.ConnectionAvailable == true)
            {
                await obsGate.WaitAsync(lifetime.Token);
                try
                {
                    if (service != peer) throw new InvalidOperationException(localization.Text("OBS disconnected before the project could be applied."));
                    var status = await peer.GetStatusAsync(lifetime.Token);
                    SetState(status);
                    if (!status.ConnectionAvailable || !status.IsFresh || status.IsRecording || status.IsPaused)
                        throw new InvalidOperationException(localization.Text("Finish the current operation or recording before importing a demo."));
                }
                finally { obsGate.Release(); }
            }
            var imported = await Task.Run(() => DemoFiles.ImportAsync(path, library, lifetime.Token), lifetime.Token);
            liveModel.SetLibrary(imported.Library);
            liveModel.SelectWorkflow(imported.WorkflowId);
            liveModel.SetProject(imported.Settings);
            if (closed) return new(2, localization.Text("Demo imported locally."));
            DisplayProject(imported.Settings);
            checkedFlow = null;
            missingStep = -1;
            checkResult.Text = workflowMessage.Text = "";
            RefreshWorkflowEditor();
            var result = await ApplyImportedDemoAsync(imported);
            if (!closed) projectNotice.Text = result.Message;
            return result;
        }
        finally
        {
            importingDemo = rendering = false;
            if (!closed) UpdateEnabled(state?.ConnectionAvailable == true);
        }
    }

    private async Task<DemoCommandResult> ApplyImportedDemoAsync(ImportedDemo imported)
    {
        if (service is not { } connected || state?.ConnectionAvailable != true)
            return new(2, localization.Text("Demo imported. Connect to OBS and choose Save project & apply to OBS to update its cards."));
        try
        {
            await obsGate.WaitAsync(lifetime.Token);
            try
            {
                if (closed || service != connected || stopPending || state?.ConnectionAvailable != true)
                    throw new InvalidOperationException(localization.Text("OBS disconnected before the project could be applied."));
                var result = await ApplyDemoToObsAsync(connected, imported, CurrentAssetsDirectory, lifetime.Token);
                SetState(result);
                if (result.ActionWarnings.Count > 0 || !result.ActionSucceeded || !result.ConnectionAvailable || !result.IsFresh)
                    return new(3, localization.Text("Demo imported. Check the OBS warnings before continuing."));
                return new(0, localization.Text("Demo imported and applied to OBS."));
            }
            finally { obsGate.Release(); }
        }
        catch (Exception error)
        {
            Diagnostics.Record("demo.apply", error);
            if (HasConnectionFailure(error) && !closed) Offline(error);
            return new(3, localization.Text("Demo imported locally. OBS update incomplete.") + " " + localization.Text(error.Message));
        }
    }

    internal static async Task<StudioStatus> ApplyDemoToObsAsync(StudioService connected, ImportedDemo imported,
        string assetsDirectory, CancellationToken token)
    {
        var project = imported.Library.Projects.Single(item => item.Id == imported.Library.ActiveProjectId);
        var workflow = project.Workflows.Single(item => item.Id == imported.WorkflowId);
        var scenes = await connected.GetWorkflowScenesAsync(token,
            workflow.Steps.Select(step => step.Scene), workflow.Steps.Select(step => step.Transition), checkStepArtwork: true);
        int missing = StudioLiveModel.FirstMissingStep(workflow, scenes);
        if (missing >= 0) throw new InvalidOperationException("Missing scenes · " + workflow.Steps[missing].Scene);
        if (connected.CheckedWorkflowStart.Recording)
            throw new InvalidOperationException("Finish the current operation or recording before importing a demo.");
        return await connected.ApplyProjectSettingsAsync(imported.Settings, assetsDirectory, token);
    }
}
