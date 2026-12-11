using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, CheckBox> subtitleLanguageTargets = new();
    private readonly List<(string Role, string Language, string Path)> subtitleResultFiles = [];
    private readonly TextBlock subtitleHint = Text("");
    private readonly Button subtitleInstall = new() { Content = "Download and install" };
    private Action? refreshSubtitleActions;
    private InstalledSubtitleTools? managedSubtitleTools;
    private bool SubtitleRequiresSrt => EnglishDubbingEnabled || settings.Subtitles.TranslationMode == "codex" || settings.Subtitles.TargetLanguages.Length > 0;
    private string[] SubtitleTargets => settings.Subtitles.TranslationMode == "codex" ? [] :
        (EnglishDubbingEnabled ? settings.Subtitles.TargetLanguages.Append("en") : settings.Subtitles.TargetLanguages)
            .Where(code => code != settings.Subtitles.Language).Distinct().ToArray();

    private FrameworkElement BuildSubtitleLanguages(ComboBox format)
    {
        var targets = new ActionStrip();
        foreach (var language in StudioTranslations.Languages)
        {
            var check = new CheckBox { Content = language.Label, IsChecked = settings.Subtitles.TargetLanguages.Contains(language.Code),
                IsEnabled = settings.Subtitles.Language != language.Code };
            AutomationProperties.SetAutomationId(check, "SubtitleTarget_" + language.Code);
            check.Click += (_, _) => UpdateSubtitleLanguageTargets(format);
            subtitleLanguageTargets.Add(language.Code, check);
            targets.Children.Add(check);
        }
        var prefs = settings.Subtitles;
        format.IsEnabled = !SubtitleRequiresSrt;
        var modes = SubtitleChoice([("codex", "Original SRT for Codex"), ("argos", "Argos Translate (offline)"),
            ("ollama", "Ollama (local language model)")], prefs.TranslationMode);
        modes.MaxWidth = 370;
        modes.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetAutomationId(modes, "SubtitleTranslationMode");
        var explanation = Text("");
        var targetGroup = Column(4);
        targetGroup.Children.Add(Heading("Translation languages"));
        targetGroup.Children.Add(targets);
        var ollama = Column(4);
        var current = OllamaSubtitleTranslation.ModelOptions.FirstOrDefault(option => option.Tag == prefs.OllamaModel);
        var choices = SubtitleChoice(OllamaSubtitleTranslation.ModelOptions
            .Select(option => (option.Tag, option.Tag + " · " + option.DownloadSize))
            .Append(("", "Custom model")), current?.Tag ?? "");
        choices.MaxWidth = 370;
        choices.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetAutomationId(choices, "SubtitleOllamaModel");
        var customModel = new TextBox { Text = current is null ? prefs.OllamaModel : "" };
        var customField = Field(customModel, "Custom model", "Enter an Ollama tag already installed on this computer.");
        var modelInfo = Text("");
        ollama.Children.Add(Field(choices, "Ollama model", "Choose a preset or use a tag already installed in Ollama."));
        ollama.Children.Add(customField);
        ollama.Children.Add(modelInfo);
        void ShowModel()
        {
            string tag = (choices.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
            customField.Visibility = tag.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            prefs.OllamaModel = tag.Length == 0 ? customModel.Text.Trim() : tag;
            var option = OllamaSubtitleTranslation.ModelOptions.FirstOrDefault(item => item.Tag == tag);
            modelInfo.Text = option is null ? "Custom models must already be installed in Ollama."
                : OllamaSubtitleTranslation.FitsHost(option)
                    ? "Suitable for this computer's RAM."
                    : "This model exceeds the recommended RAM budget.";
            refreshSubtitleActions?.Invoke();
        }
        choices.SelectionChanged += (_, _) => { ShowModel(); SavePreferences(); };
        customModel.TextChanged += (_, _) => ShowModel();
        customModel.LostFocus += (_, _) => SavePreferences();
        ShowModel();
        void PresentRoute()
        {
            targetGroup.Visibility = prefs.TranslationMode == "codex" ? Visibility.Collapsed : Visibility.Visible;
            ollama.Visibility = prefs.TranslationMode == "ollama" ? Visibility.Visible : Visibility.Collapsed;
            explanation.Text = prefs.TranslationMode switch
            {
                "ollama" => "Ollama translates each selected language on this computer. Download and install prepares the local runtime and model.",
                "argos" => "Keep the original subtitles and save one SRT for each translation. Translation runs locally on the CPU.",
                _ => "Generate the original SRT, open its folder and attach the file to your Codex chat."
            };
        }
        modes.SelectionChanged += (_, _) =>
        {
            if (modes.SelectedItem is not ComboBoxItem { Tag: string value }) return;
            prefs.TranslationMode = value;
            PresentRoute();
            UpdateSubtitleLanguageTargets(format);
        };
        PresentRoute();
        return Card(Field(modes, "Translation method", "Choose how to translate the original subtitles after recording."), explanation, targetGroup, ollama);
    }

    private void UpdateSubtitleLanguageTargets(ComboBox format)
    {
        var prefs = settings.Subtitles;
        prefs.TargetLanguages = subtitleLanguageTargets.Where(item => item.Value.IsChecked == true).Select(item => item.Key).ToArray();
        format.IsEnabled = !SubtitleRequiresSrt;
        var selected = format.IsEnabled ? prefs.Format : "srt";
        format.SelectedItem = format.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, selected));
        SavePreferences();
        refreshSubtitleActions?.Invoke();
    }

    private FrameworkElement BuildSubtitleHardware(Expander manualTools, TextBox ffmpeg)
    {
        var prefs = settings.Subtitles;
        var hardware = SubtitleChoice([("custom", "Existing tools"), ("cpu", "CPU"), ("amd", "AMD GPU (Vulkan)"),
            ("intel", "Intel GPU (Vulkan)"), ("cuda", "NVIDIA GPU (CUDA)")], prefs.Hardware);
        hardware.MaxWidth = 370;
        hardware.HorizontalAlignment = HorizontalAlignment.Left;
        var details = Text("");
        AutomationProperties.SetAutomationId(hardware, "SubtitleHardware");
        AutomationProperties.SetAutomationId(subtitleInstall, "InstallSubtitleTools");
        Help(subtitleInstall, "Download the selected speech recognition tools, translation models and dubbing voice to your user folder.");
        void Show()
        {
            bool custom = prefs.Hardware == "custom";
            manualTools.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            managedSubtitleTools = custom ? null : SubtitleToolInstaller.FindInstalled(prefs.Hardware, ffmpeg.Text.Trim());
            details.Text = prefs.Hardware switch
            {
                "cpu" => "CPU recognition works without a graphics driver.",
                "amd" or "intel" => "Install a graphics driver with Vulkan 1.2 support for this GPU.",
                "cuda" => "Requires a compatible 64-bit NVIDIA driver for CUDA 12.4.",
                _ => "Use the local speech engine, model and executable paths below."
            };
            refreshSubtitleActions?.Invoke();
        }
        hardware.SelectionChanged += (_, _) =>
        {
            if (hardware.SelectedItem is not ComboBoxItem { Tag: string value }) return;
            prefs.Hardware = value;
            Show();
            SavePreferences();
        };
        Show();
        return Card(Field(hardware, "Speech recognition hardware", "Choose the hardware for local speech recognition or use tools already installed."),
            details);
    }

    private void RefreshSubtitleActions(string customModel, string ffmpegPath)
    {
        var prefs = settings.Subtitles;
        bool custom = prefs.Hardware == "custom";
        bool targets = SubtitleTargets.Length > 0;
        bool sourceNeeded = (targets || EnglishDubbingEnabled) && prefs.Language == "auto";
        bool modelNeeded = targets && prefs.TranslationMode == "ollama" && string.IsNullOrWhiteSpace(prefs.OllamaModel);
        var modelOption = OllamaSubtitleTranslation.ModelOptions.FirstOrDefault(option => option.Tag == prefs.OllamaModel);
        bool largeModel = targets && prefs.TranslationMode == "ollama" && modelOption is not null
            && !OllamaSubtitleTranslation.FitsHost(modelOption);
        bool dubTranslationNeeded = EnglishDubbingEnabled && prefs.Language != "en" && prefs.TranslationMode == "codex";
        bool dubVoiceNeeded = DubVoiceMissing;
        bool dubSampleNeeded = DubSampleMissing;
        bool dubDecoderNeeded = EnglishDubbingEnabled && SubtitleToolInstaller.FindDubbingDecoder(ffmpegPath.Trim()) is null;
        bool speechReady = custom ? !string.IsNullOrWhiteSpace(customModel) : managedSubtitleTools is not null;
        bool translationReady = !targets || (!sourceNeeded && !modelNeeded && (prefs.TranslationMode != "argos" ||
            SubtitleTargets.All(code => SubtitleTranslation.IsReady(prefs.Language, code))));
        subtitleHint.Text = sourceNeeded ? "Choose the spoken language to enable translations."
            : modelNeeded ? "Enter an Ollama model tag."
            : largeModel ? "This model exceeds the recommended RAM budget."
            : !speechReady && !custom ? "Download and install this hardware package before generating subtitles."
            : !translationReady ? "Download and install the models for the selected translation languages."
            : dubTranslationNeeded ? "Choose Argos or Ollama to generate the English SRT for dubbing."
            : dubVoiceNeeded ? (ManagedDubbing ? "Download and install the selected dubbing voice."
                : "Choose an English Piper ONNX model and its matching ONNX JSON file.")
            : dubDecoderNeeded ? "Download and install FFmpeg and FFprobe for dubbing."
            : dubSampleNeeded ? "Choose a sample of your voice for Qwen." : "";
        subtitleHint.Visibility = subtitleHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        subtitleGenerate.IsEnabled = subtitleJob is null && speechReady && translationReady && !sourceNeeded && !largeModel &&
            !dubTranslationNeeded && !dubVoiceNeeded && !dubDecoderNeeded && !dubSampleNeeded &&
            !string.IsNullOrWhiteSpace(subtitleMedia.Text);
        subtitleInstall.IsEnabled = subtitleJob is null && !sourceNeeded && !modelNeeded && !largeModel &&
            (!custom || targets || ManagedDubbing || dubDecoderNeeded);
        RefreshDubProfile();
    }

    private async Task InstallSubtitleToolsAsync(string ffmpegPath, ProgressBar bar, CancellationTokenSource job)
    {
        var prefs = settings.Subtitles;
        var accelerator = prefs.Hardware;
        var source = prefs.Language;
        var targets = SubtitleTargets.ToArray();
        var outputMode = prefs.TranslationMode;
        var model = prefs.OllamaModel;
        string voiceProfile = dubProfile;
        bool prepareVoice = ManagedDubbing;
        bool prepareDecoder = EnglishDubbingEnabled;
        bool speech = accelerator != "custom";
        var download = new Progress<FileDownloadProgress>(file =>
        {
            if (closed || subtitleJob != job || job.IsCancellationRequested) return;
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            string received = FileDownloadProgress.FormatBytes(file.ReceivedBytes, culture);
            bar.IsIndeterminate = file.Percent is null or >= 100;
            if (file.TotalBytes is long total && file.Percent is double percent)
            {
                if (percent >= 100)
                    subtitleStatus.Text = string.Format(culture,
                        localization.Text("Downloaded {0} · {1}. Preparing the next step…"), file.Name, received);
                else
                {
                    bar.Value = percent;
                    subtitleStatus.Text = string.Format(culture, localization.Text("Downloading {0} · {1}% · {2} / {3}"),
                        file.Name, percent.ToString("0.0", culture), received, FileDownloadProgress.FormatBytes(total, culture));
                }
            }
            else subtitleStatus.Text = string.Format(culture, localization.Text("Downloading {0} · {1} received"), file.Name, received);
        });
        if (speech)
        {
            subtitleStatus.Text = "Installing speech recognition tools…";
            var installed = await Task.Run(() => SubtitleToolInstaller.InstallAsync(accelerator, job.Token, ffmpegPath, download), job.Token);
            if (closed) return;
            managedSubtitleTools = installed;
        }
        if (targets.Length > 0)
        {
            bar.IsIndeterminate = true;
            subtitleStatus.Text = "Installing translation tools and models…";
            var progress = new Progress<string>(key =>
            {
                if (closed || subtitleJob != job || job.IsCancellationRequested) return;
                subtitleStatus.Text = key;
                bar.IsIndeterminate = true;
            });
            if (outputMode == "ollama")
                await Task.Run(() => OllamaSubtitleTranslation.PrepareAsync(model, progress, job.Token, download), job.Token);
            else
                await Task.Run(() => SubtitleTranslation.InstallAsync(source, targets, progress, job.Token, download), job.Token);
        }
        if (prepareDecoder)
        {
            bar.IsIndeterminate = true;
            subtitleStatus.Text = "Preparing FFmpeg and FFprobe for dubbing…";
            await SubtitleToolInstaller.InstallDubbingDecoderAsync(ffmpegPath, job.Token, downloads: download);
        }
        if (prepareVoice)
        {
            bar.IsIndeterminate = true;
            var progress = new Progress<string>(key =>
            {
                if (closed || subtitleJob != job || job.IsCancellationRequested) return;
                subtitleStatus.Text = key;
                bar.IsIndeterminate = true;
            });
            await DubVoiceInstaller.InstallAsync(voiceProfile, progress, job.Token, download);
        }
        if (!closed) subtitleStatus.Text = "Subtitle tools are ready.";
    }

    private async Task GenerateSubtitleFilesAsync(SubtitleRequest request, ProgressBar bar, CancellationToken token)
    {
        var prefs = settings.Subtitles;
        string[] targets = SubtitleTargets.ToArray();
        var outputMode = prefs.TranslationMode;
        var model = prefs.OllamaModel;
        if (prefs.Hardware != "custom")
        {
            if (managedSubtitleTools is not { } installed)
                throw new SubtitleExtractionException("Download and install this hardware package before generating subtitles.");
            request = request with { Engine = "whisper.cpp", EnginePath = installed.EnginePath, FfmpegPath = installed.FfmpegPath,
                ModelPath = installed.ModelPath, Accelerator = prefs.Hardware };
        }
        subtitleStatus.Text = "Transcribing…";
        var original = await Task.Run(() => SubtitleTranscriber.ExtractAsync(request, token), token);
        if (closed) return;
        subtitleResultFiles.Add(("Original", request.Language, original));
        RenderSubtitleResults();
        string? english = request.Language == "en" ? original : null;
        int translatedCount = 0;
        foreach (var target in targets)
        {
            token.ThrowIfCancellationRequested();
            bar.IsIndeterminate = false;
            bar.Value = 100d * translatedCount / targets.Length;
            var label = StudioTranslations.Languages.FirstOrDefault(language => language.Code == target)?.Label ?? target;
            subtitleStatus.Text = string.Format(localization.Text("Translating subtitles into {0} ({1} of {2})…"),
                localization.Text(label), translatedCount + 1, targets.Length);
            var translated = outputMode == "ollama"
                ? await Task.Run(() => OllamaSubtitleTranslation.TranslateAsync(original, request.Language, target, model, token), token)
                : await Task.Run(() => SubtitleTranslation.TranslateAsync(original, request.MediaPath, request.Language, target, token), token);
            if (closed) return;
            subtitleResultFiles.Add(("Translation", target, translated));
            if (target == "en") english = translated;
            translatedCount++;
            RenderSubtitleResults();
        }
        if (EnglishDubbingEnabled && english is not null)
        {
            bar.IsIndeterminate = true;
            await ExportEnglishDubAsync(request, english, new Progress<int>(value =>
            {
                if (closed || token.IsCancellationRequested || subtitleJob?.Token != token) return;
                bar.IsIndeterminate = value < 0;
                if (value >= 0) bar.Value = value;
                subtitleStatus.Text = value < 0 ? "Writing the English audio and video files…" : "Generating English audio…";
            }), token);
        }
        if (!closed) subtitleStatus.Text = EnglishDubbingEnabled ? "Post-production files saved" : "Subtitles saved";
    }

    private void RenderSubtitleResults()
    {
        subtitleOutput.Text = string.Join("\n", subtitleResultFiles.Select(file =>
        {
            var language = StudioTranslations.Languages.FirstOrDefault(item => item.Code == file.Language)?.Label;
            return localization.Text(file.Role) + (language is null ? "" : " · " + language) + "   " + file.Path;
        }));
    }
}
