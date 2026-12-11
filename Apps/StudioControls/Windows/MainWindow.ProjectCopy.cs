using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private async Task<bool> DuplicateProjectAsync(LibraryDraft source, ProjectSettings settings)
    {
        if (!await CanLeaveProjectAsync() || closed) return false;
        string T(string key) => localization.Text(key);
        var pane = Column(10);
        var scroll = new ScrollViewer { Content = pane, MaxHeight = Math.Max(180, root.ActualHeight - 210) };
        var wizard = Dialog("Duplicate project", scroll, "Next");
        var identity = Column(8);
        var cards = Column(8);
        var branding = Column(8);
        var review = Column(8);
        StackPanel[] pages = [identity, cards, branding, review];
        string[] headings = ["Project", "Project & cards", "Branding", "Workflows"];
        var progress = Heading("");
        pane.Children.Add(progress);
        foreach (var page in pages) pane.Children.Add(page);
        var error = Text("");
        pane.Children.Add(error);
        int index = 0;
        bool busy = false, copied = false;

        TextBox Field(StackPanel page, string title, string value, int maximum, bool multiline = false)
        {
            var input = new TextBox { MaxLength = maximum, Text = value, AcceptsReturn = multiline,
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap };
            string caption = T(title);
            AutomationProperties.SetName(input, caption);
            page.Children.Add(Text(caption));
            page.Children.Add(input);
            return input;
        }

        identity.Children.Add(Text(source.Project.Name));
        string defaultName = source.Project.Name.Length > 96 ? source.Project.Name[..96] : source.Project.Name;
        var name = Field(identity, "Project name", defaultName + " (2)", 100);
        var eyebrow = Field(cards, "Label above title", settings.Eyebrow, 70);
        var subtitle = Field(cards, "Subtitle", settings.Subtitle, 180);
        var description = Field(cards, "Description", settings.Description, 600, multiline: true);
        var links = Enumerable.Range(0, 3).Select(i => Field(branding, T("Link") + " " + (i + 1),
            settings.Links.ElementAtOrDefault(i) ?? "", 150)).ToArray();
        var vibeWare = new CheckBox { Content = T("This project is VibeWare"), IsChecked = settings.VibeWare };
        var retainLogo = new CheckBox { Content = T("Keep project logo"), IsChecked = settings.Logo.Length > 0,
            Visibility = settings.Logo.Length > 0 ? Visibility.Visible : Visibility.Collapsed };
        branding.Children.Add(vibeWare);
        branding.Children.Add(retainLogo);

        void ShowPage()
        {
            progress.Text = $"{index + 1}/{pages.Length} · {T(headings[index])}";
            for (int page = 0; page < pages.Length; page++)
                pages[page].Visibility = page == index ? Visibility.Visible : Visibility.Collapsed;
            wizard.PrimaryButtonText = T(index == pages.Length - 1 ? "Duplicate project" : "Next");
            wizard.SecondaryButtonText = index > 0 ? T("Back") : "";
            wizard.IsPrimaryButtonEnabled = index != 0 || !string.IsNullOrWhiteSpace(name.Text);
            error.Text = "";
            if (index != pages.Length - 1) return;
            review.Children.Clear();
            review.Children.Add(Heading(name.Text.Trim()));
            foreach (var flow in source.Project.Workflows)
                review.Children.Add(Text($"{flow.Name} · {flow.Steps.Length} {T("Steps")}"));
        }

        name.TextChanged += (_, _) =>
        {
            if (index == 0) wizard.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text);
        };
        wizard.Opened += (_, _) => { name.Focus(FocusState.Programmatic); name.SelectAll(); };
        wizard.Closing += (_, args) => args.Cancel = busy && !closed;
        wizard.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            if (!busy) { index--; ShowPage(); }
        };
        wizard.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (busy) return;
            if (index < pages.Length - 1)
            {
                index++;
                ShowPage();
                return;
            }
            var deferral = args.GetDeferral();
            busy = true;
            wizard.IsPrimaryButtonEnabled = wizard.IsSecondaryButtonEnabled = false;
            try
            {
                var draft = source.Apply(new(LibraryEditKind.DuplicateProject, source.Project.Id, name.Text.Trim()));
                string logo = retainLogo.IsChecked == true
                    ? Path.GetFullPath(Path.Combine(DemoFiles.AssetsDirectory(source.Project.Id), settings.Logo)) : "";
                var values = settings with { Name = draft.Project.Name, Eyebrow = eyebrow.Text.Trim(),
                    Subtitle = subtitle.Text.Trim(), Description = description.Text.Trim(),
                    Links = links.Select(link => link.Text.Trim()).ToArray(),
                    VibeWare = vibeWare.IsChecked == true, Logo = logo };
                copied = await CommitLibraryAsync(draft.Library, draft.WorkflowId, values);
                if (!copied) error.Text = workflowMessage.Text;
            }
            catch (Exception failure) when (failure is ArgumentException or IOException)
            { error.Text = T(failure.Message); }
            finally
            {
                busy = false;
                wizard.IsPrimaryButtonEnabled = wizard.IsSecondaryButtonEnabled = true;
                deferral.Complete();
            }
            if (copied && !closed) wizard.Hide();
        };
        ShowPage();
        await ShowModalAsync(wizard);
        return copied;
    }
}
