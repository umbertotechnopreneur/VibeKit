using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private async Task VerifyDemoTransferUiAsync()
    {
        if (!UiSmoke.Enabled || service is not null || client is not null || LocalSettings.VerificationDirectory is null)
            throw new InvalidOperationException("An isolated demo library is required.");
        string path = Path.Combine(Path.GetTempPath(), "StudioControls-" + Guid.NewGuid().ToString("N") + ".demo.json");
        var fake = new LiveDeskTestClient { Recording = false, Scenes = ["Intro", "Thank you"] };
        try
        {
            navigation.SelectedItem = navigation.MenuItems[5];
            await UiSmoke.WaitForAsync(() => exportDemo.IsLoaded && importDemo.IsLoaded);
            var twoLinks = (liveModel.Project ?? new()) with { Links = ["example.invalid", "example.invalid/demo"] };
            liveModel.SetProject(twoLinks);
            DisplayProject(twoLinks);
            if (!ReadProject().Links.SequenceEqual(twoLinks.Links))
                throw new InvalidOperationException("The spare link editor added a link to the demo.");
            if (!exportDemo.IsEnabled || !importDemo.IsEnabled ||
                !Equals(exportDemo.Content, localization.Text("Export demo")) ||
                !Equals(importDemo.Content, localization.Text("Import and apply")) ||
                AutomationProperties.GetHelpText(importDemo) != localization.Text(ActionDescriptions["Import and apply"]) ||
                projectFields.Keys.Any(key => key.StartsWith("Chapter") || key.StartsWith("Compare")))
                throw new InvalidOperationException("The Project page must offer demo transfer and leave step captions to the editor.");

            navigation.SelectedItem = workflowPage;
            var editing = OpenWorkflowDialogAsync(() => EditStepAsync(CurrentWorkflow!, 0));
            ContentDialog? dialog = null;
            try
            {
                await UiSmoke.WaitForAsync(() =>
                {
                    dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                        .Select(popup => FindDialog(popup.Child)).FirstOrDefault(candidate => candidate is not null);
                    return dialog is not null;
                });
                var body = (StackPanel)((ScrollViewer)dialog!.Content).Content;
                var chapters = body.Children.OfType<Expander>().Single(group => Equals(group.Header, localization.Text("Chapter")));
                chapters.IsExpanded = true;
                var firstField = (StackPanel)((StackPanel)chapters.Content).Children[0];
                firstField.Children.OfType<TextBox>().Single().Text = "A chapter for this step";
                Button? primary = null;
                await UiSmoke.WaitForAsync(() => (primary = FindPrimary(dialog!)) is { IsEnabled: true });
                UiSmoke.Invoke(primary!);
                await editing.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                if (!editing.IsCompleted)
                {
                    dialog?.Hide();
                    await editing.WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            var flow = CurrentWorkflow!;
            if (flow.Steps[0].Cards?.Chapter != "A chapter for this step" ||
                flow.Steps[1].Cards?.Chapter == flow.Steps[0].Cards?.Chapter)
                throw new InvalidOperationException("Editing a step changed another step’s cards.");

            string before = projectFields["Name"].Text;
            projectFields["Name"].Text = "Portable demo smoke";
            await ExportDemoAsync(path);
            if (!DemoPackage.Parse(File.ReadAllBytes(path)).Project.Links.SequenceEqual(twoLinks.Links))
                throw new InvalidOperationException("Editing the project title changed the exported link list.");
            bool dirtyRejected = false;
            try { await ImportDemoAsync(path); }
            catch (InvalidOperationException) { dirtyRejected = true; }
            if (!dirtyRejected) throw new InvalidOperationException("CLI import discarded unsaved project changes.");
            projectFields["Name"].Text = before;
            var offline = await ImportDemoAsync(path);
            var restored = CurrentWorkflow;
            if (offline.ExitCode != 2 || projectFields["Name"].Text != "Portable demo smoke" ||
                ProjectFormDirty || restored is null || restored.Id != flow.Id || !restored.Steps.SequenceEqual(flow.Steps))
                throw new InvalidOperationException("The offline demo did not round-trip into the Project and Workflow pages.");

            service = new StudioService(fake);
            SetState(new StudioStatus { SceneName = "Intro" });
            var applied = await ImportDemoAsync(path);
            if (applied.ExitCode != 0 || fake.ArtworkWrites < StudioCatalog.Default.CardSources.Length)
                throw new InvalidOperationException("Import did not apply the project cards to compatible synthetic OBS.");
            int writes = fake.ArtworkWrites;
            fake.Scenes = ["Intro"];
            var incomplete = await ImportDemoAsync(path);
            if (incomplete.ExitCode != 3 || !incomplete.Message.Contains(localization.Text("Thank you"), StringComparison.Ordinal) ||
                fake.ArtworkWrites != writes || fake.StopCalls != 0)
                throw new InvalidOperationException("A missing scene must leave the import local without writing to OBS.");
            fake.Recording = true;
            bool recordingRejected = false;
            try { await ImportDemoAsync(path + ".missing"); }
            catch (InvalidOperationException) { recordingRejected = true; }
            if (!recordingRejected || fake.ArtworkWrites != writes)
                throw new InvalidOperationException("The importer must check live recording status before touching local artwork.");
        }
        finally
        {
            File.Delete(path);
            service = null;
            liveModel.Disconnect();
            UpdateEnabled(false);
        }

        static Button? FindPrimary(DependencyObject item)
        {
            if (item is Button { Name: "PrimaryButton" } button) return button;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(item); i++)
                if (FindPrimary(VisualTreeHelper.GetChild(item, i)) is { } primary) return primary;
            return null;
        }
    }
}
