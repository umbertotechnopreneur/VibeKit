using VibeKit.StudioControls.Core;

internal static class OperationalPreferencesTests
{
    internal static async Task Persistence()
    {
        string directory = Directory.CreateTempSubdirectory("studio-preferences-").FullName;
        try
        {
            string path = Path.Combine(directory, "studio-preferences.json");
            var windows = new StudioLiveModel();
            var gtk = new StudioLiveModel();
            var defaults = windows.LoadPreferences(path);
            gtk.LoadPreferences(path);
            if (!defaults.Timer.RecordCountdown || defaults.ScreenPresets["Overview"] != new Framing())
                throw new InvalidOperationException("Both frontends must see the same first-run defaults.");

            var timer = defaults.Timer with { FreeSeconds = 42, RecordCountdown = false };
            await windows.SaveTimerAsync(timer);
            var saved = await gtk.SavePresetAsync("Detail", new(3, -60, 25));
            if (saved.Timer != timer || windows.LoadPreferences(path).ScreenPresets["Detail"] != new Framing(3, -60, 25))
                throw new InvalidOperationException("A slot edit overwrote another session's timer preferences.");

            var original = await File.ReadAllTextAsync(path);
            try { await windows.SavePresetAsync("Detail", new(5, 0, 0)); }
            catch (ArgumentException) { }
            try { await gtk.SaveTimerAsync(timer with { WarningSeconds = -10 }); }
            catch (ArgumentException) { }
            if (await File.ReadAllTextAsync(path) != original || gtk.Preferences.Timer != timer)
                throw new InvalidOperationException("A rejected edit changed persisted or active preferences.");

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try { await gtk.SavePresetAsync("Detail", new(), cancelled.Token); }
            catch (OperationCanceledException) { }
            if (await File.ReadAllTextAsync(path) != original)
                throw new InvalidOperationException("Cancellation must preserve the last completed preferences.");
        }
        finally { Directory.Delete(directory, true); }
    }

    internal static async Task WindowsSnapshotReader()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = Directory.CreateTempSubdirectory("studio-prefs-reader-").FullName;
        try
        {
            string path = Path.Combine(directory, "studio-preferences.json");
            var model = new StudioLiveModel();
            var prefs = model.LoadPreferences(path);
            await model.SaveTimerAsync(prefs.Timer);
            Task<StudioPreferences> update;
            using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                update = model.SavePresetAsync("Detail", new(2.5, 10, -10));
                await Task.Delay(60);
            }
            var result = await update;
            if (result.ScreenPresets["Detail"] != new Framing(2.5, 10, -10))
                throw new Exception("A transient Windows reader prevented a valid preferences edit.");
        }
        finally { Directory.Delete(directory, true); }
    }

    internal static Task ActiveSelection()
    {
        var first = new Workflow(WorkflowLibrary.NewId(), "One", null, []);
        var second = new Workflow(WorkflowLibrary.NewId(), "Two", null, []);
        var project = new WorkflowProject(WorkflowLibrary.NewId(), "Studio", [first, second]);
        var library = new WorkflowLibrary(1, project.Id, [project]);
        var model = new StudioLiveModel();
        model.SetLibrary(library);
        if (model.ActiveWorkflow != first || model.SelectWorkflow(second.Id) != second)
            throw new InvalidOperationException("Selection must use the active project's workflow.");
        model.SetLibrary(library with { Projects = [project with { Workflows = [first] }] });
        if (model.ActiveWorkflow != first)
            throw new InvalidOperationException("Removing the selected workflow must select the remaining workflow.");
        try { model.SelectWorkflow(second.Id); }
        catch (ArgumentException) { return Task.CompletedTask; }
        throw new InvalidOperationException("A removed workflow cannot receive live commands.");
    }
}
