using System.Text.Json;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;
using global::Windows.Media.Core;
using global::Windows.Media.Playback;
using global::Windows.Storage;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private sealed record VoiceCalibration(string Sample, string Transcript);

    private void RestoreVoiceCalibration()
    {
        // Synthetic startup checks must not read the user's calibration.
        if (LocalSettings.VerificationDirectory is not null || !File.Exists(VoiceCalibrationPath)) return;
        try
        {
            var calibration = JsonSerializer.Deserialize<VoiceCalibration>(File.ReadAllBytes(VoiceCalibrationPath),
                SettingsStore.JsonOptions);
            if (calibration is null) return;
            if (File.Exists(calibration.Sample)) dubSample.Text = calibration.Sample;
            dubTranscript.Text = calibration.Transcript ?? "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Diagnostics.Record("dub.calibration.read", error);
            subtitleStatus.Text = localization.Text("Could not read the voice calibration.");
        }
    }

    private void SaveVoiceCalibration()
    {
        if (LocalSettings.VerificationDirectory is not null) return;
        try
        {
            Directory.CreateDirectory(RecordedVoiceSamplesDirectory);
            var data = new VoiceCalibration(dubSample.Text, dubTranscript.Text);
            LocalSettings.WriteAtomic(VoiceCalibrationPath, JsonSerializer.SerializeToUtf8Bytes(data, SettingsStore.JsonOptions));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Record("dub.calibration.save", error);
            subtitleStatus.Text = localization.Text("Could not save the voice calibration.");
        }
    }

    private async Task PreviewCalibrationVoiceAsync()
    {
        if (closed || subtitleJob is not null) return;
        string source = dubSample.Text;
        var profile = DubVoiceInstaller.Find("qwen");
        var decoder = SubtitleToolInstaller.FindDubbingDecoder(settings.Subtitles.FfmpegPath ?? "");
        if (profile is null || decoder is null || !File.Exists(source))
        {
            subtitleStatus.Text = localization.Text("Install Qwen and FFmpeg, then choose or record a voice sample.");
            return;
        }

        string transcript = dubTranscript.Text;
        string spoken = settings.Subtitles.Language;
        var language = SubtitleChoice([("auto", "Auto"), ("en", "English"), ("it", "Italian"), ("de", "German"),
            ("fr", "French"), ("es", "Spanish"), ("pt", "Portuguese"), ("ru", "Russian"), ("zh", "Chinese"),
            ("ja", "Japanese"), ("ko", "Korean")], spoken == "vi" ? "auto" : spoken);
        var phrase = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 1200, MaxHeight = 154 };
        string LanguageCode() => (language.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
        phrase.Text = StandardPreviewPhrase(LanguageCode());
        language.SelectionChanged += (_, _) => phrase.Text = StandardPreviewPhrase(LanguageCode());
        var body = Column(8);
        var status = Text("");
        var progressBar = new ProgressBar { IsIndeterminate = false, Visibility = Visibility.Collapsed };
        body.Children.Add(status);
        body.Children.Add(progressBar);
        body.Children.Add(Field(language, "Preview language", "Choose the language you want the preview to speak."));
        body.Children.Add(Field(phrase, "Preview phrase", "A test phrase is provided in the selected language. You can edit it."));
        var playerView = new MediaPlayerElement { AreTransportControlsEnabled = true,
            Height = 110, Visibility = Visibility.Collapsed };
        body.Children.Add(playerView);
        var dialog = Dialog("Preview my voice", body, "Generate preview", "Close", preferredWidth: 600, preferredHeight: 580);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        using var previewDirectory = new CalibrationScratch();
        using var player = new MediaPlayer { AutoPlay = false };
        playerView.SetMediaPlayer(player);
        var elapsed = new Stopwatch();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        string currentPhase = "Preparing the voice sample…";
        void UpdateProgress() => status.Text = $"{localization.Text(currentPhase)} · {elapsed.Elapsed:mm\\:ss}";
        timer.Tick += (_, _) => UpdateProgress();
        bool generating = false;
        Task? generation = null;
        Task? saving = null;
        string? playback = null;
        var replay = new Button { Content = localization.Text("Replay"), IsEnabled = false };
        replay.Click += (_, _) =>
        {
            if (!player.PlaybackSession.CanSeek) return;
            player.PlaybackSession.Position = TimeSpan.Zero;
            player.Play();
        };
        var save = new Button { Content = localization.Text("Save WAV…"), IsEnabled = false };
        save.Click += (_, _) => saving = SavePreviewAsync();
        var actions = new ActionStrip { Visibility = Visibility.Collapsed };
        actions.Children.Add(replay);
        actions.Children.Add(save);
        body.Children.Add(actions);

        void UpdateButton()
        {
            dialog.IsPrimaryButtonEnabled = !generating && !string.IsNullOrWhiteSpace(phrase.Text);
            replay.IsEnabled = !generating && playback is not null;
            save.IsEnabled = !generating && playback is not null && saving is not { IsCompleted: false };
        }
        phrase.TextChanged += (_, _) => UpdateButton();
        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            if (!generating && !string.IsNullOrWhiteSpace(phrase.Text))
                generation = GenerateAsync();
        };
        UpdateButton();
        await ShowModalAsync(dialog);
        request.Cancel();
        if (generation is not null) await generation;
        if (saving is not null) await saving;
        player.Source = null;

        async Task SavePreviewAsync()
        {
            if (playback is not { } file || generating) return;
            save.IsEnabled = false;
            try
            {
                string? destination = await PickSavePathAsync("voice-preview", "WAV audio", ".wav");
                if (destination is null || request.IsCancellationRequested) return;
                await Task.Run(() => File.Copy(file, destination, overwrite: true), request.Token);
                status.Text = localization.Text("Voice preview saved.");
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception error)
            {
                Diagnostics.Record("dub.calibration.export", error);
                if (!request.IsCancellationRequested) status.Text = localization.Text("Could not save the voice preview.");
            }
            finally { if (!request.IsCancellationRequested) save.IsEnabled = !generating; }
        }

        async Task GenerateAsync()
        {
            generating = true;
            UpdateButton();
            string text = phrase.Text;
            string selectedLanguage = LanguageCode() switch
            {
                "it" => "Italian", "de" => "German", "fr" => "French", "es" => "Spanish", "pt" => "Portuguese",
                "ru" => "Russian", "zh" => "Chinese", "ja" => "Japanese", "ko" => "Korean", "en" => "English", _ => "Auto"
            };
            player.Pause();
            currentPhase = "Preparing the voice sample…";
            elapsed.Restart();
            progressBar.Visibility = Visibility.Visible;
            progressBar.IsIndeterminate = true;
            UpdateProgress();
            timer.Start();
            try
            {
                using var stage = new CalibrationScratch();
                string phrasePath = Path.Combine(stage.Path, "phrase.txt");
                string transcriptPath = Path.Combine(stage.Path, "reference.txt");
                string output = Path.Combine(stage.Path, "preview.wav");
                await File.WriteAllTextAsync(phrasePath, text, request.Token);
                await File.WriteAllTextAsync(transcriptPath, transcript, request.Token);
                await SubtitleTranscriber.RunAsync(profile.Python,
                    ["-B", Path.Combine(AppContext.BaseDirectory, "DubRecording.py"), "--engine", "qwen",
                     "--model", profile.Model, "--reference", source, "--reference-text", transcriptPath,
                     "--ffmpeg", decoder, "--work-dir", stage.Path, "--preview-text", phrasePath,
                     "--preview-language", selectedLanguage, "--preview-output", output],
                    stage.Path, "Could not synthesize the voice preview.", request.Token,
                    phase: new Progress<string>(message =>
                    {
                        if (!generating || request.IsCancellationRequested) return;
                        currentPhase = message;
                        UpdateProgress();
                    }), workerMemoryLimit: DubVoiceInstaller.QwenMemoryLimit);
                request.Token.ThrowIfCancellationRequested();
                string rendered = Path.Combine(previewDirectory.Path, "preview-" + Guid.NewGuid().ToString("N") + ".wav");
                File.Move(output, rendered);
                var file = await StorageFile.GetFileFromPathAsync(rendered);
                request.Token.ThrowIfCancellationRequested();
                player.Source = MediaSource.CreateFromStorageFile(file);
                playback = rendered;
                playerView.Visibility = actions.Visibility = Visibility.Visible;
                player.Play();
                status.Text = localization.Text("Voice preview ready.");
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (SubtitleExtractionException error)
            {
                Diagnostics.Record("dub.calibration.preview", error);
                if (!request.IsCancellationRequested) status.Text = localization.Text(error.Message);
            }
            catch (Exception error)
            {
                Diagnostics.Record("dub.calibration.preview", error);
                if (!request.IsCancellationRequested)
                    status.Text = localization.Text("Could not synthesize the voice preview.");
            }
            finally
            {
                timer.Stop();
                progressBar.IsIndeterminate = false;
                progressBar.Visibility = Visibility.Collapsed;
                generating = false;
                if (!request.IsCancellationRequested) UpdateButton();
            }
        }
    }

    private static string StandardPreviewPhrase(string language) => language switch
    {
        "it" => "Ciao, sono Umbi. Benvenuti nel mio laboratorio. Venite, ho qualcosa da farvi vedere.",
        "de" => "Hallo, ich bin Umbi. Willkommen in meinem Labor. Kommt rein, ich möchte euch etwas zeigen.",
        "fr" => "Salut, c’est Umbi. Bienvenue dans mon labo. Entrez, j’ai quelque chose à vous montrer.",
        "es" => "Hola, soy Umbi. Bienvenidos a mi laboratorio. Pasen, tengo algo que mostrarles.",
        "pt" => "Olá, sou o Umbi. Bem-vindos ao meu laboratório. Entrem, tenho algo para mostrar.",
        "ru" => "Привет, я Умби. Добро пожаловать в мою лабораторию. Заходите, я хочу вам кое-что показать.",
        "zh" => "大家好，我是 Umbi。欢迎来到我的实验室。进来吧，我有东西想给你们看。",
        "ja" => "こんにちは、ウンビです。私のラボへようこそ。どうぞ、お見せしたいものがあります。",
        "ko" => "안녕하세요, 움비입니다. 제 실험실에 오신 걸 환영합니다. 들어오세요. 보여드릴 게 있어요.",
        _ => "Hi, I’m Umbi. Welcome to my lab. Come on in, I’ve got something to show you."
    };

    private sealed class CalibrationScratch : IDisposable
    {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("studio-voice-preview-");
        internal string Path => folder.FullName;
        public void Dispose()
        {
            try { folder.Delete(recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Diagnostics.Record("dub.calibration.preview.cleanup", error); }
        }
    }
}
