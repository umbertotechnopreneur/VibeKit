using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private readonly CheckBox dubEnglish = new() { Content = "Generate English audio" };
    private readonly CheckBox dubVideo = new() { Content = "Also export a video with both audio tracks" };
    private readonly TextBox dubVoice = new() { PlaceholderText = "en_US-lessac-medium.onnx" };
    private readonly TextBox dubRanges = new() { PlaceholderText = "0-35,255-287" };
    private readonly TextBox dubPython = new() { PlaceholderText = "python.exe" };
    private readonly TextBox dubSample = new() { IsReadOnly = true };
    private readonly TextBox dubTranscript = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 1200 };
    private readonly TextBlock dubProfileInfo = Text("");
    private readonly TextBlock dubProfileState = Text("");
    private readonly Button dubPreview = new() { Content = "Play voice preview" };
    private string dubProfile = "piper";
    private bool EnglishDubbingEnabled => dubEnglish.IsChecked == true;
    private bool ManagedDubbing => EnglishDubbingEnabled && dubProfile != "custom";
    private bool DubVoiceMissing => EnglishDubbingEnabled && (ManagedDubbing
        ? DubVoiceInstaller.Find(dubProfile) is null
        : !File.Exists(dubVoice.Text.Trim()) || !File.Exists(dubVoice.Text.Trim() + ".json"));
    private bool DubSampleMissing => EnglishDubbingEnabled && dubProfile == "qwen" && !File.Exists(dubSample.Text);

    private FrameworkElement BuildEnglishDubbing(ComboBox format)
    {
        var fields = Column();
        var prefs = settings.Subtitles;
        dubVoice.Text = prefs.DubbingVoicePath ?? "";
        dubPython.Text = prefs.DubbingPythonPath ?? "";
        dubProfile = prefs.DubbingProfile is "piper" or "kokoro" or "qwen" or "custom" ? prefs.DubbingProfile
            : string.IsNullOrWhiteSpace(dubVoice.Text) ? "piper" : "custom";
        var profiles = SubtitleChoice([("piper", "Light · Piper · CPU"), ("kokoro", "Balanced · Kokoro · CPU"),
            ("qwen", "Voice matching · Qwen3-TTS · NVIDIA CUDA"), ("custom", "Existing Piper tools")], dubProfile);
        profiles.MaxWidth = 410;
        profiles.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetAutomationId(profiles, "DubbingVoiceProfile");
        AutomationProperties.SetAutomationId(dubEnglish, "GenerateEnglishAudio");
        Help(dubEnglish, "Create an English audio track locally after generating the subtitles.");
        fields.Children.Add(Field(profiles, "Voice profile", "Choose a voice based on download size, hardware and whether you want to use your own voice."));
        fields.Children.Add(dubProfileInfo);
        fields.Children.Add(dubProfileState);
        fields.Children.Add(dubPreview);
        var custom = Column();
        custom.Children.Add(SubtitlePathField(dubVoice, "English Piper voice",
            "Choose an English Piper ONNX model with its matching configuration file.", "Browse…", ".onnx",
            path => prefs.DubbingVoicePath = path));
        custom.Children.Add(SubtitlePathField(dubPython, "Dubbing Python executable",
            "Choose the Python installation that already has Piper, or leave blank to use python.exe on PATH.", "Browse…", ".exe",
            path => prefs.DubbingPythonPath = path));
        fields.Children.Add(custom);
        var reference = Column();
        RestoreVoiceCalibration();
        var chooseSample = new Button { Content = "Choose voice sample…" };
        chooseSample.Click += async (_, _) =>
        {
            string? file = await PickSubtitleFileAsync([".wav", ".mp3", ".m4a", ".flac", ".ogg"]);
            if (file is not null) dubSample.Text = file;
        };
        var recordSample = new Button { Content = "Record voice sample…" };
        AutomationProperties.SetAutomationId(recordSample, "RecordDubVoiceSample");
        recordSample.Click += async (_, _) => await RecordDubVoiceSampleAsync();
        var sampleActions = new ActionStrip();
        var previewSample = ActionButton("Preview my voice", PreviewCalibrationVoiceAsync);
        sampleActions.Children.Add(chooseSample);
        sampleActions.Children.Add(recordSample);
        sampleActions.Children.Add(previewSample);
        reference.Children.Add(Field(dubSample, "Your voice sample", VoiceSampleHelp));
        reference.Children.Add(sampleActions);
        reference.Children.Add(Text(VoiceSampleHelp));
        reference.Children.Add(Field(dubTranscript, "Sample transcript (optional)",
            "Paste the exact words spoken in the sample to improve voice matching."));
        fields.Children.Add(reference);
        fields.Children.Add(Field(dubRanges, "Keep original audio ranges (seconds)",
            "Optional. Enter whole or decimal seconds, for example 0-35,255-287, to keep your opening and closing audio."));
        fields.Children.Add(dubVideo);
        fields.Visibility = Visibility.Collapsed;
        dubEnglish.Click += (_, _) =>
        {
            fields.Visibility = EnglishDubbingEnabled ? Visibility.Visible : Visibility.Collapsed;
            UpdateSubtitleLanguageTargets(format);
        };
        dubVoice.TextChanged += (_, _) => refreshSubtitleActions?.Invoke();
        dubSample.TextChanged += (_, _) =>
        {
            SaveVoiceCalibration();
            refreshSubtitleActions?.Invoke();
        };
        dubTranscript.TextChanged += (_, _) => SaveVoiceCalibration();
        dubPreview.Click += async (_, _) =>
        {
            var voice = DubVoiceInstaller.Find(dubProfile);
            if (voice is null || !File.Exists(voice.Preview)) return;
            try
            {
                var file = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(voice.Preview);
                await global::Windows.System.Launcher.LaunchFileAsync(file);
            }
            catch (Exception error) { Diagnostics.Record("dub.preview", error); }
        };
        void ShowProfile()
        {
            custom.Visibility = dubProfile == "custom" ? Visibility.Visible : Visibility.Collapsed;
            reference.Visibility = dubProfile == "qwen" ? Visibility.Visible : Visibility.Collapsed;
            dubProfileInfo.Text = dubProfile switch
            {
                "piper" => "Downloads private Python, Piper and a 63 MB English voice. Runs on the CPU.",
                "kokoro" => "Downloads private Python, ONNX Runtime, Kokoro and about 354 MB of model and voices. Runs on the CPU.",
                "qwen" => "Downloads private Python, PyTorch CUDA 12.8 and Qwen3-TTS 1.7B. Requires several GB of storage and a compatible NVIDIA driver. Uses a sample of your voice.",
                _ => "Use a Python installation and a Piper voice already on this PC."
            };
            RefreshDubProfile();
        }
        profiles.SelectionChanged += (_, _) =>
        {
            if (profiles.SelectedItem is not ComboBoxItem { Tag: string selected }) return;
            dubProfile = prefs.DubbingProfile = selected;
            SavePreferences();
            ShowProfile();
            refreshSubtitleActions?.Invoke();
        };
        ShowProfile();
        return Card(Heading("English dubbing"), dubEnglish, fields);
    }

    private void RefreshDubProfile()
    {
        InstalledDubVoice? installed = DubVoiceInstaller.Find(dubProfile);
        dubProfileState.Visibility = dubProfile == "custom" ? Visibility.Collapsed : Visibility.Visible;
        dubProfileState.Text = installed is null ? "Voice not installed. Select Download and install." : "Voice ready on this PC.";
        dubPreview.Visibility = installed is not null && File.Exists(installed.Preview) ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task ExportEnglishDubAsync(SubtitleRequest request, string english, IProgress<int> progress, CancellationToken token)
    {
        const string failed = "Could not generate the English dub. Check the voice profile, SRT timing and output folder.";
        string media = Path.GetFullPath(request.MediaPath);
        string directory = Path.GetDirectoryName(media)!;
        InstalledDubVoice? installed = DubVoiceInstaller.Find(dubProfile);
        if (ManagedDubbing && installed is null) throw new SubtitleExtractionException("Install the selected dubbing voice first.");
        string python = installed?.Python ?? SubtitleTranscriber.ResolveTool(dubPython.Text.Trim(), "python.exe",
            "Select Python with Piper already installed.");
        string ffmpeg = SubtitleToolInstaller.FindDubbingDecoder(request.FfmpegPath) ?? throw new SubtitleExtractionException(failed);
        string ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
        bool mux = dubVideo.IsChecked == true;
        List<string> arguments = ["-B", Path.Combine(AppContext.BaseDirectory, "DubRecording.py"),
            "--media", media, "--srt", english, "--ffmpeg", ffmpeg, "--ffprobe", ffprobe,
            "--audio-track", request.AudioTrack.ToString(CultureInfo.InvariantCulture), "--keep-original", dubRanges.Text.Trim(), "--progress"];
        if (installed is not null) arguments.AddRange(["--engine", dubProfile, "--model", installed.Model]);
        else arguments.AddRange(["--voice", Path.GetFullPath(dubVoice.Text.Trim())]);
        if (mux) arguments.Add("--mux");
        subtitleStatus.Text = "Generating English audio…";
        // Keep the recording closed to writers until the dubbed outputs have been published.
        using var recording = ClosedRecording.Open(media);
        // Keep scratch files on the output volume so publication can use a rename. The host
        // owns their cleanup because cancellation can end Python before its finally blocks.
        string stage = Path.Combine(directory, ".studio-dub-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            arguments.AddRange(["--work-dir", stage]);
            if (dubProfile == "qwen")
            {
                arguments.AddRange(["--reference", dubSample.Text]);
                if (!string.IsNullOrWhiteSpace(dubTranscript.Text))
                {
                    string transcriptPath = Path.Combine(stage, "reference.txt");
                    await File.WriteAllTextAsync(transcriptPath, dubTranscript.Text, token);
                    arguments.AddRange(["--reference-text", transcriptPath]);
                }
            }
            await SubtitleTranscriber.RunAsync(python, arguments, directory, failed, token, progress: progress,
                workerMemoryLimit: dubProfile == "qwen" ? DubVoiceInstaller.QwenMemoryLimit : null);
        }
        finally
        {
            try { Directory.Delete(stage, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Diagnostics.Record("dub.output.cleanup", error); }
        }
        if (closed) return;
        string stem = Path.Combine(directory, Path.GetFileNameWithoutExtension(media));
        subtitleResultFiles.Add(("English audio", "en", stem + ".dub.en.m4a"));
        if (mux) subtitleResultFiles.Add(("Video with English audio", "en", stem + ".dub.en.mkv"));
        RenderSubtitleResults();
    }
}
