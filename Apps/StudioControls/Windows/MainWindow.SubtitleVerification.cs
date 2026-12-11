using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private async Task VerifySubtitleUiAsync()
    {
        if (!UiSmoke.Enabled || LocalSettings.VerificationDirectory is not { } isolated || service is not null || client is not null)
            throw new InvalidOperationException("Subtitle checks require isolated settings.");
        var page = navigation.MenuItems.OfType<NavigationViewItem>().Single(item => Equals(item.Content, localization.Text("Subtitles")));
        navigation.SelectedItem = page;
        await UiSmoke.WaitForAsync(() => subtitleGenerate.IsLoaded && subtitleGenerate.ActualWidth > 0);
        var content = (ScrollViewer)page.Tag;
        var hardware = (ComboBox)Find(content, "SubtitleHardware")!;
        if (hardware.SelectedIndex != 1 || !subtitleInstall.IsEnabled)
            throw new InvalidOperationException("A fresh installation must offer the managed CPU package immediately.");
        if (Find(content, "ResetLocalAiTools") is not Button reset || !reset.IsEnabled)
            throw new InvalidOperationException("Local AI cleanup must be available beside the setup tools.");
        var cleanup = ResetPostProductionToolsAsync("");
        ContentDialog? confirmation = null;
        try
        {
            await UiSmoke.WaitForAsync(() =>
            {
                confirmation = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                    .Select(popup => FindDialog(popup.Child)).FirstOrDefault(item =>
                        Equals(item?.Title, localization.Text("Nuke all")));
                return confirmation is not null;
            });
            if (confirmation!.DefaultButton != ContentDialogButton.Close)
                throw new InvalidOperationException("AI cleanup must default to cancel.");
        }
        finally
        {
            confirmation?.Hide();
            await cleanup;
        }
        hardware.SelectedIndex = 0;
        await UiSmoke.WaitForAsync(() => Find(content, "SubtitleModel") is not null);
        var engine = (ComboBox)Find(content, "SubtitleEngine")!;
        var track = (ComboBox)Find(content, "SubtitleTrack")!;
        var route = (ComboBox)Find(content, "SubtitleTranslationMode")!;
        var language = (ComboBox)Find(content, "SubtitleLanguage")!;
        var model = (TextBox)Find(content, "SubtitleModel")!;
        var media = Path.Combine(isolated, "synthetic-recording.wav");
        var modelFile = Path.Combine(isolated, "synthetic-model.bin");
        File.WriteAllBytes(media, []);
        File.WriteAllBytes(modelFile, []);
        try
        {
            if (subtitleGenerate.IsEnabled || subtitleLastRecording.IsEnabled || engine.SelectedIndex != 0 || track.SelectedIndex != 0 ||
                route.SelectedIndex != 0 || language.SelectedItem is not ComboBoxItem { Tag: "en" } || SubtitleTargets.Length != 0)
                throw new InvalidOperationException("Missing input and model must disable subtitle generation.");
            hardware.SelectedIndex = 1;
            if (!subtitleInstall.IsEnabled || settings.Subtitles.Hardware != "cpu")
                throw new InvalidOperationException("The CPU setup must be available in an isolated directory.");
            hardware.SelectedIndex = 0;
            route.SelectedIndex = 1;
            subtitleLanguageTargets["it"].IsChecked = true;
            UpdateSubtitleLanguageTargets((ComboBox)Find(content, "SubtitleFormat")!);
            if (!subtitleInstall.IsEnabled || LocalSettings.Load(out _).Subtitles.TargetLanguages is not ["it"])
                throw new InvalidOperationException("Argos language selection did not persist.");
            route.SelectedIndex = 2;
            if (!subtitleInstall.IsEnabled || settings.Subtitles.TranslationMode != "ollama")
                throw new InvalidOperationException("The selected Ollama route must offer local setup.");
            route.SelectedIndex = 0;
            if (SubtitleTargets.Length != 0 || subtitleInstall.IsEnabled)
                throw new InvalidOperationException("Codex handoff must only produce original subtitles.");
            engine.SelectedIndex = 1;
            track.SelectedIndex = 2;
            await UiSmoke.WaitForAsync(() => Find(content, "SubtitleCliField") is FrameworkElement { Visibility: Visibility.Visible });
            if (LocalSettings.Load(out _).Subtitles is not { Engine: "whisper.cpp", AudioTrack: 3 })
                throw new InvalidOperationException("The selected subtitle engine and track were not persisted.");
            engine.SelectedIndex = 0;
            await UiSmoke.WaitForAsync(() => Find(content, "SubtitleCliField") is not FrameworkElement { Visibility: Visibility.Visible });
            SetLastSubtitleRecording(media);
            UiSmoke.Invoke(subtitleLastRecording);
            await UiSmoke.WaitForAsync(() => subtitleMedia.Text == media);
            if (subtitleGenerate.IsEnabled) throw new InvalidOperationException("A recording alone enabled transcription.");
            model.Text = modelFile;
            await UiSmoke.WaitForAsync(() => subtitleGenerate.IsEnabled);
        }
        finally
        {
            subtitleMedia.Text = "";
            model.Text = "";
            SetLastSubtitleRecording(null);
            track.SelectedIndex = 0;
            engine.SelectedIndex = 0;
            File.Delete(modelFile);
            File.Delete(media);
        }

        static DependencyObject? Find(DependencyObject target, string id)
        {
            if (AutomationProperties.GetAutomationId(target) == id) return target;
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(target); index++)
                if (Find(VisualTreeHelper.GetChild(target, index), id) is { } hit) return hit;
            return null;
        }
    }
}
