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
    private bool SubtitleRequiresSrt => settings.Subtitles.TranslationMode == "codex" || settings.Subtitles.TargetLanguages.Length > 0;
    private string[] SubtitleTargets => settings.Subtitles.TranslationMode == "codex" ? [] : settings.Subtitles.TargetLanguages;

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
        AutomationProperties.SetAutomationId(modes, "SubtitleTranslationMode");
        var explanation = Text("");
        var targetGroup = Column(4);
        targetGroup.Children.Add(Heading("Translation languages"));
        targetGroup.Children.Add(targets);
        var model = new TextBox { Text = prefs.OllamaModel };
        AutomationProperties.SetAutomationId(model, "SubtitleOllamaModel");
        var ollama = Column(4);
        ollama.Children.Add(Field(model, "Ollama model", "Enter the local model tag, for example qwen2.5:7b. Download and install fetches the model through Ollama."));
        var previous = prefs.OllamaModel;
        model.TextChanged += (_, _) =>
        {
            prefs.OllamaModel = model.Text.Trim();
            refreshSubtitleActions?.Invoke();
        };
        void SaveModel()
        {
            if (prefs.OllamaModel == previous) return;
            previous = prefs.OllamaModel;
            SavePreferences();
        }
        model.LostFocus += (_, _) => SaveModel();
        Closed += (_, _) => SaveModel();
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
        var details = Text("");
        AutomationProperties.SetAutomationId(hardware, "SubtitleHardware");
        AutomationProperties.SetAutomationId(subtitleInstall, "InstallSubtitleTools");
        Help(subtitleInstall, "Install the selected local speech engine and any models needed for your translation languages.");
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
            details, subtitleInstall);
    }

    private void RefreshSubtitleActions(string customModel)
    {
        var prefs = settings.Subtitles;
        bool custom = prefs.Hardware == "custom";
        bool targets = SubtitleTargets.Length > 0;
        bool sourceNeeded = targets && prefs.Language == "auto";
        bool modelNeeded = targets && prefs.TranslationMode == "ollama" && string.IsNullOrWhiteSpace(prefs.OllamaModel);
        bool speechReady = custom ? !string.IsNullOrWhiteSpace(customModel) : managedSubtitleTools is not null;
        bool translationReady = !targets || (!sourceNeeded && !modelNeeded && (prefs.TranslationMode != "argos" ||
            prefs.TargetLanguages.All(code => SubtitleTranslation.IsReady(prefs.Language, code))));
        subtitleHint.Text = sourceNeeded ? "Choose the spoken language to enable translations."
            : modelNeeded ? "Enter an Ollama model tag."
            : !speechReady && !custom ? "Download and install this hardware package before generating subtitles."
            : !translationReady ? "Download and install the models for the selected translation languages." : "";
        subtitleHint.Visibility = subtitleHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        subtitleGenerate.IsEnabled = subtitleJob is null && speechReady && translationReady && !string.IsNullOrWhiteSpace(subtitleMedia.Text);
        subtitleInstall.IsEnabled = subtitleJob is null && !sourceNeeded && !modelNeeded && (!custom || targets);
    }

    private async Task InstallSubtitleToolsAsync(string ffmpegPath, ProgressBar bar, CancellationTokenSource job)
    {
        var prefs = settings.Subtitles;
        var accelerator = prefs.Hardware;
        var source = prefs.Language;
        var targets = SubtitleTargets.ToArray();
        var outputMode = prefs.TranslationMode;
        var model = prefs.OllamaModel;
        bool speech = accelerator != "custom";
        if (speech)
        {
            subtitleStatus.Text = "Installing speech recognition tools…";
            bar.IsIndeterminate = false;
            bar.Value = 0;
            var progress = new Progress<double>(value =>
            {
                if (!closed && subtitleJob == job && !bar.IsIndeterminate) bar.Value = Math.Clamp(value, 0, 100);
            });
            var installed = await Task.Run(() => SubtitleToolInstaller.InstallAsync(accelerator, progress, job.Token, ffmpegPath), job.Token);
            if (closed) return;
            managedSubtitleTools = installed;
        }
        if (targets.Length > 0)
        {
            bar.IsIndeterminate = true;
            subtitleStatus.Text = "Installing translation tools and models…";
            var progress = new Progress<string>(key =>
            {
                if (!closed && subtitleJob == job) subtitleStatus.Text = key;
            });
            if (outputMode == "ollama")
                await Task.Run(() => OllamaSubtitleTranslation.PrepareAsync(model, progress, job.Token), job.Token);
            else
                await Task.Run(() => SubtitleTranslation.InstallAsync(source, targets, progress, job.Token), job.Token);
        }
        if (!closed) subtitleStatus.Text = "Subtitle tools are ready.";
    }

    private async Task GenerateSubtitleFilesAsync(SubtitleRequest request, CancellationToken token)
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
        foreach (var target in targets)
        {
            token.ThrowIfCancellationRequested();
            subtitleStatus.Text = "Translating subtitles…";
            var translated = outputMode == "ollama"
                ? await Task.Run(() => OllamaSubtitleTranslation.TranslateAsync(original, request.Language, target, model, token), token)
                : await Task.Run(() => SubtitleTranslation.TranslateAsync(original, request.MediaPath, request.Language, target, token), token);
            if (closed) return;
            subtitleResultFiles.Add(("Translation", target, translated));
            RenderSubtitleResults();
        }
        subtitleStatus.Text = "Subtitles saved";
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
