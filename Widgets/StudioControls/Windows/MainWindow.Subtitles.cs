using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;
using global::Windows.Storage.Pickers;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private readonly TextBox subtitleMedia = new() { IsReadOnly = true };
    private readonly TextBlock subtitleStatus = Text("");
    private readonly TextBlock subtitleOutput = new() { TextWrapping = TextWrapping.Wrap, Tag = NativeLocalization.UserText, IsTextSelectionEnabled = true };
    private readonly Button subtitleLastRecording = new() { Content = "Use last saved recording" };
    private readonly Button subtitleGenerate = new() { Content = "Generate subtitles" };
    private CancellationTokenSource? subtitleJob;

    private FrameworkElement BuildSubtitles()
    {
        var prefs = settings.Subtitles;
        var form = Column();
        var paths = Column();
        AutomationProperties.SetAutomationId(subtitleGenerate, "GenerateSubtitles");
        const string recordingHelp = "Select a video or audio file to transcribe.";
        var recordingButtons = new ActionStrip();
        var chooseRecording = new Button { Content = "Choose recording…" };
        Help(chooseRecording, recordingHelp);
        chooseRecording.Click += async (_, _) =>
        {
            var path = await PickSubtitleFileAsync([".mkv", ".mp4", ".mov", ".flv", ".ts", ".m4v", ".avi", ".webm", ".mp3", ".m4a", ".aac", ".flac", ".wav", ".ogg", ".opus"]);
            if (path is not null) subtitleMedia.Text = path;
        };
        recordingButtons.Children.Add(chooseRecording);
        Help(subtitleLastRecording, "Use the file from the most recent confirmed OBS stop.");
        subtitleLastRecording.Click += (_, _) =>
        {
            if (File.Exists(prefs.LastRecording)) subtitleMedia.Text = prefs.LastRecording;
            else subtitleStatus.Text = "The last recording is unavailable here. Choose a local file.";
        };
        subtitleLastRecording.IsEnabled = !string.IsNullOrWhiteSpace(prefs.LastRecording);
        recordingButtons.Children.Add(subtitleLastRecording);
        form.Children.Add(Card(Field(subtitleMedia, "Recording file", recordingHelp), recordingButtons));

        var engine = SubtitleChoice([("ffmpeg-whisper", "FFmpeg (integrated Whisper)"), ("whisper.cpp", "whisper.cpp (local)")], prefs.Engine);
        var language = SubtitleChoice(new[] { ("auto", "Detect automatically") }
            .Concat(StudioTranslations.Languages.Select(item => (item.Code, item.Label))), prefs.Language);
        var format = SubtitleChoice([("srt", "SRT"), ("vtt", "WebVTT")], SubtitleRequiresSrt ? "srt" : prefs.Format);
        AutomationProperties.SetAutomationId(language, "SubtitleLanguage");
        AutomationProperties.SetAutomationId(format, "SubtitleFormat");
        var track = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        for (int number = 1; number <= 6; number++) track.Items.Add(number.ToString());
        track.SelectedIndex = prefs.AudioTrack - 1;
        AutomationProperties.SetAutomationId(engine, "SubtitleEngine");
        AutomationProperties.SetAutomationId(track, "SubtitleTrack");
        form.Children.Add(Card(Heading("Speech recognition"), ResponsiveColumns(820, 3,
            Field(language, "Spoken language", "Choose the language you spoke in the recording."),
            Field(track, "Audio track", "Choose the audio track that contains the voice you want to transcribe."),
            Field(format, "Subtitle format", "SRT works with video editors. WebVTT works with web players."))));

        var model = new TextBox { Text = prefs.ModelPath ?? "" };
        AutomationProperties.SetAutomationId(model, "SubtitleModel");
        if (string.IsNullOrWhiteSpace(model.Text))
        {
            foreach (var name in new[] { "ggml-base-q5_1.bin", "ggml-base.bin" })
            {
                var installed = Path.Combine(LocalSettings.DirectoryPath, "models", name);
                if (File.Exists(installed)) { model.Text = installed; break; }
            }
        }
        var whisper = new TextBox { Text = prefs.EnginePath ?? "", PlaceholderText = "whisper-cli.exe" };
        var ffmpeg = new TextBox { Text = prefs.FfmpegPath ?? "", PlaceholderText = "ffmpeg.exe" };
        const string toolHelp = "Leave blank to use the executable on PATH, or choose its location.";
        paths.Children.Add(Field(engine, "Engine", "Select FFmpeg with the Whisper filter or a separate whisper.cpp executable."));
        paths.Children.Add(SubtitlePathField(model, "Whisper model", "Select a local GGML model. Use a multilingual model for Italian.",
            "Choose model…", ".bin", value => prefs.ModelPath = value));
        var modelsLink = new HyperlinkButton { Content = "Download a model", NavigateUri = new("https://huggingface.co/ggerganov/whisper.cpp/tree/main") };
        Help(modelsLink, "Open the whisper.cpp model library to choose a GGML model.");
        paths.Children.Add(modelsLink);
        paths.Children.Add(SubtitlePathField(ffmpeg, "FFmpeg executable", toolHelp, "Browse…", ".exe", value => prefs.FfmpegPath = value));
        var cliField = SubtitlePathField(whisper, "Whisper executable", toolHelp, "Browse…", ".exe", value => prefs.EnginePath = value);
        AutomationProperties.SetAutomationId(cliField, "SubtitleCliField");
        paths.Children.Add(cliField);
        cliField.Visibility = prefs.Engine == "whisper.cpp" ? Visibility.Visible : Visibility.Collapsed;
        var manualTools = DetailSection("Local tools and model", "Select the Whisper model. Both tools can also be found on PATH.", paths,
            open: string.IsNullOrWhiteSpace(model.Text));
        form.Children.Add(BuildSubtitleLanguages(format));
        form.Children.Add(BuildSubtitleHardware(manualTools, ffmpeg));
        form.Children.Add(manualTools);

        engine.SelectionChanged += (_, _) =>
        {
            if (engine.SelectedItem is not ComboBoxItem { Tag: string value }) return;
            prefs.Engine = value;
            cliField.Visibility = value == "whisper.cpp" ? Visibility.Visible : Visibility.Collapsed;
            SavePreferences();
        };
        language.SelectionChanged += (_, _) =>
        {
            if (language.SelectedItem is not ComboBoxItem { Tag: string value }) return;
            prefs.Language = value;
            foreach (var (code, item) in subtitleLanguageTargets)
            {
                item.IsEnabled = code != value;
                if (!item.IsEnabled) item.IsChecked = false;
            }
            UpdateSubtitleLanguageTargets(format);
        };
        format.SelectionChanged += (_, _) =>
        {
            if (!SubtitleRequiresSrt && format.SelectedItem is ComboBoxItem { Tag: string value })
            { prefs.Format = value; SavePreferences(); }
        };
        track.SelectionChanged += (_, _) =>
        {
            if (track.SelectedIndex >= 0) { prefs.AudioTrack = track.SelectedIndex + 1; SavePreferences(); }
        };

        var editable = new ContentControl { Content = form, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var cancel = new Button { Content = "Cancel", Visibility = Visibility.Collapsed };
        var folder = new Button { Content = "Open output folder", Visibility = Visibility.Collapsed };
        var progress = new ProgressBar { Maximum = 100, Visibility = Visibility.Collapsed };
        var actions = new ActionStrip();
        foreach (var item in new FrameworkElement[] { subtitleGenerate, folder, cancel }) actions.Children.Add(item);
        AutomationProperties.SetLiveSetting(subtitleStatus, AutomationLiveSetting.Polite);
        Help(subtitleGenerate, "Save a subtitle file beside the recording.");
        Help(cancel, "Cancel the current download or subtitle job.");
        Help(folder, "Show the saved subtitle file in File Explorer.");
        cancel.Click += (_, _) => { subtitleJob?.Cancel(); cancel.IsEnabled = false; };
        folder.Click += (_, _) =>
        {
            try
            {
                var lastOutput = subtitleResultFiles.LastOrDefault().Path;
                if (lastOutput is not null && File.Exists(lastOutput))
                {
                    var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    Process.Start(new ProcessStartInfo(explorer, "/select,\"" + lastOutput + "\"") { UseShellExecute = false })?.Dispose();
                }
                else subtitleStatus.Text = "Could not open the selected location.";
            }
            catch (Exception error) { Diagnostics.Record("subtitles.folder", error); subtitleStatus.Text = "Could not open the selected location."; }
        };
        void EnableGeneration() => RefreshSubtitleActions(model.Text);
        refreshSubtitleActions = EnableGeneration;
        model.TextChanged += (_, _) => EnableGeneration();
        subtitleMedia.TextChanged += (_, _) =>
        {
            subtitleStatus.Text = subtitleOutput.Text = "";
            subtitleResultFiles.Clear();
            folder.Visibility = Visibility.Collapsed;
            EnableGeneration();
        };
        EnableGeneration();
        async Task RunJobAsync(bool install)
        {
            if (closed || subtitleJob is not null) return;
            using var job = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            subtitleJob = job;
            editable.IsEnabled = false;
            EnableGeneration();
            cancel.IsEnabled = true;
            cancel.Visibility = progress.Visibility = Visibility.Visible;
            progress.IsIndeterminate = true;
            try
            {
                if (install) await InstallSubtitleToolsAsync(ffmpeg.Text.Trim(), progress, job);
                else
                {
                    subtitleResultFiles.Clear();
                    subtitleOutput.Text = "";
                    folder.Visibility = Visibility.Collapsed;
                    var request = new SubtitleRequest(subtitleMedia.Text, whisper.Text.Trim(), model.Text.Trim(), ffmpeg.Text.Trim(),
                        prefs.Language, SubtitleRequiresSrt ? "srt" : prefs.Format, prefs.Engine, prefs.AudioTrack);
                    await GenerateSubtitleFilesAsync(request, job.Token);
                }
            }
            catch (OperationCanceledException) when (job.IsCancellationRequested)
            { if (!closed) subtitleStatus.Text = install ? "Installation cancelled." : "Transcription cancelled."; }
            catch (SubtitleExtractionException error)
            { if (!closed) subtitleStatus.Text = error.Code; }
            catch (OllamaSubtitleException error)
            { if (!closed) subtitleStatus.Text = error.Message; }
            catch (Exception error)
            {
                Diagnostics.Record("subtitles.extract", error);
                if (!closed) subtitleStatus.Text = install ? "Could not install the subtitle tools." : "Could not generate subtitles.";
            }
            finally
            {
                subtitleJob = null;
                if (!closed)
                {
                    editable.IsEnabled = true;
                    progress.IsIndeterminate = false;
                    cancel.Visibility = progress.Visibility = Visibility.Collapsed;
                    folder.Visibility = subtitleResultFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                    EnableGeneration();
                }
            }
        }
        subtitleGenerate.Click += async (_, _) => await RunJobAsync(install: false);
        subtitleInstall.Click += async (_, _) => await RunJobAsync(install: true);
        localization.LanguageChanged += RenderSubtitleResults;
        var page = Column();
        page.Children.Add(Text("Create timed subtitles from a saved recording on this computer."));
        page.Children.Add(editable);
        page.Children.Add(subtitleHint);
        page.Children.Add(actions);
        page.Children.Add(progress);
        page.Children.Add(subtitleStatus);
        page.Children.Add(subtitleOutput);
        return page;
    }

    private static ComboBox SubtitleChoice(IEnumerable<(string Value, string Label)> choices, string selected)
    {
        var control = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (value, label) in choices)
        {
            var item = new ComboBoxItem { Tag = value, Content = label };
            control.Items.Add(item);
            if (value == selected) control.SelectedItem = item;
        }
        return control;
    }

    private StackPanel SubtitlePathField(TextBox input, string label, string help, string action, string extension, Action<string> store)
    {
        var field = Column(2);
        var browse = new Button { Content = action };
        AutomationProperties.SetName(browse, label);
        Help(browse, help);
        var saved = input.Text.Trim();
        void SavePath()
        {
            var value = input.Text.Trim();
            if (value == saved) return;
            saved = value;
            store(value);
            SavePreferences();
        }
        input.LostFocus += (_, _) => SavePath();
        Closed += (_, _) => SavePath();
        browse.Click += async (_, _) =>
        {
            var path = await PickSubtitleFileAsync([extension]);
            if (path is not null) { input.Text = path; SavePath(); }
        };
        field.Children.Add(FieldLabel(input, label, help));
        field.Children.Add(WithTrailing(input, browse));
        return field;
    }

    private async Task<string?> PickSubtitleFileAsync(string[] extensions)
    {
        try
        {
            var picker = new FileOpenPicker();
            foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            return closed ? null : file?.Path;
        }
        catch (Exception error)
        {
            Diagnostics.Record("subtitles.pick", error);
            if (!closed) subtitleStatus.Text = "Could not open the selected location.";
            return null;
        }
    }

    private void SetLastSubtitleRecording(string? path)
    {
        // A confirmed stop can still omit an output path. The most recent receipt wins.
        settings.Subtitles.LastRecording = path ?? "";
        subtitleLastRecording.IsEnabled = !string.IsNullOrWhiteSpace(path);
        SavePreferences();
    }
}
