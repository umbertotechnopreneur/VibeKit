using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private Action? refreshPostProductionStorage;

    private FrameworkElement BuildPostProductionGuide()
    {
        var guide = Column(7);
        string[] instructions =
        [
            "Stop and save the recording in OBS. Select Use last saved recording or choose the video file.",
            "Choose the main spoken language and the audio track with your voice. For a demo mainly in Italian, choose Italian and add English as a translation language.",
            "Choose a translation method. Ollama rewrites timed captions using a local language model. Argos Translate uses local language packs. Both keep the original timestamps and save a separate SRT for each language. Original SRT for Codex exports the source captions for you to share manually.",
            "Use Download and install for the selected tools, then Generate subtitles. Open the output folder and review the original and translated captions beside the recording.",
            "To make an English audio track, enable English dubbing and select a voice. Set the ranges to keep the original intro or outro. The English subtitle timing drives the separate audio file."
        ];
        foreach (string instruction in instructions)
            guide.Children.Add(Text(instruction));
        return DetailSection("After recording", "From your saved video to subtitles, translations and English audio.", guide);
    }

    private FrameworkElement BuildPostProductionStorage()
    {
        var storage = Column(10);
        storage.Children.Add(Text("Voice and translation downloads can use several GB. These folders are separate from the files next to your recording."));
        storage.Children.Add(Text("Folder sizes include subfolders. Some rows overlap."));
        var feedback = Text("");
        storage.Children.Add(feedback);
        var rows = new List<(string Path, TextBlock Size)>();

        AddPath("Application files", AppContext.BaseDirectory);
        AddPath("Studio Controls data", LocalSettings.DirectoryPath);
        AddPath("Whisper and FFmpeg downloads", SubtitleToolInstaller.Root);
        AddPath("Ollama engine download", OllamaSubtitleTranslation.ManagedEngineDirectory);
        AddPath("Ollama models for this user", OllamaUserModelsDirectory());
        storage.Children.Add(Text("If Studio Controls reuses an Ollama service, that service may store models in a different folder."));
        AddPath("Translation runtime", SubtitleTranslation.DirectoryPath);
        AddPath("Translation model files", SubtitleTranslation.Models);
        AddPath("Voice engines and models", DubVoiceInstaller.Root);
        AddPath("Recorded voice samples", RecordedVoiceSamplesDirectory);
        var section = DetailSection("Storage and paths", "Find the app, engines, models and voice samples on disk.", storage);
        CancellationTokenSource? scan = null;
        section.Collapsed += (_, _) => scan?.Cancel();
        section.Expanding += (_, _) => RefreshSizes();
        refreshPostProductionStorage = () => { if (section.IsExpanded) RefreshSizes(); };
        return section;

        async void RefreshSizes()
        {
            scan?.Cancel();
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            scan = request;
            foreach (var row in rows) row.Size.Text = "Calculating size…";
            try
            {
                foreach (var (path, size) in rows)
                {
                    string result = await Task.Run(() => ReadFolderSize(path, request.Token), request.Token);
                    if (request.IsCancellationRequested) return;
                    size.Text = result;
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            finally { if (ReferenceEquals(scan, request)) scan = null; }
        }

        void AddPath(string label, string path)
        {
            var value = Text(path);
            value.Tag = NativeLocalization.UserText;
            value.IsTextSelectionEnabled = true;
            var open = new Button { Content = "Open folder" };
            ToolTipService.SetToolTip(open, path);
            open.Click += (_, _) =>
            {
                try
                {
                    if (!Directory.Exists(path))
                    {
                        feedback.Text = "This folder has not been created yet.";
                        return;
                    }
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
                    feedback.Text = "";
                }
                catch (Exception error)
                {
                    Diagnostics.Record("postproduction.storage.open", error);
                    feedback.Text = "Could not open the selected location.";
                }
            };
            var title = Heading(label);
            var row = Column(3);
            row.Children.Add(title);
            row.Children.Add(value);
            var size = Text("");
            size.VerticalAlignment = VerticalAlignment.Center;
            rows.Add((path, size));
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            actions.Children.Add(size);
            actions.Children.Add(open);
            storage.Children.Add(WithTrailing(row, actions));
        }
    }

    private async Task ResetPostProductionToolsAsync(string ffmpegPath)
    {
        if (closed || subtitleJob is not null) return;
        string rootDirectory = LocalSettings.DirectoryPath;
        var details = Column(8);
        details.Children.Add(Text("Remove all Studio Controls downloads for local speech recognition, translation and dubbing?"));
        details.Children.Add(Text("Recordings, subtitles, voice samples and the shared Ollama model library are kept."));
        foreach (string relative in ManagedAiCleanup.WindowsFolders)
        {
            var path = Text(Path.Combine(rootDirectory, relative));
            path.Tag = NativeLocalization.UserText;
            path.IsTextSelectionEnabled = true;
            details.Children.Add(path);
        }
        var dialog = Dialog("Nuke all", new ScrollViewer { Content = details, MaxHeight = 400 }, "Remove downloads");
        dialog.DefaultButton = ContentDialogButton.Close;
        bool removing = false;
        dialog.Closing += (_, args) => args.Cancel = removing && !closed;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (removing || closed || subtitleJob is not null) { args.Cancel = true; return; }
            var deferral = args.GetDeferral();
            removing = true;
            dialog.IsPrimaryButtonEnabled = false;
            var feedback = Text("Removing local AI downloads…");
            details.Children.Add(feedback);
            try
            {
                var (removed, failed) = await Task.Run(() =>
                {
                    int count = 0;
                    var failures = new List<string>();
                    foreach (var relative in ManagedAiCleanup.WindowsFolders)
                    {
                        if (lifetime.IsCancellationRequested) break;
                        try
                        {
                            if (ManagedAiCleanup.RemoveWindowsFolder(rootDirectory, relative)) count++;
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        {
                            Diagnostics.Record("postproduction.cleanup", error);
                            failures.Add(Path.Combine(rootDirectory, relative));
                        }
                    }
                    return (count, failures);
                });
                if (closed) return;
                string result = removed == 0 ? "No managed AI downloads to remove." : "Local AI downloads removed.";
                if (failed.Count > 0)
                {
                    result = "Some local AI downloads could not be removed.";
                    feedback.Text = result;
                    foreach (var path in failed)
                        details.Children.Add(new TextBlock { Text = path, Tag = NativeLocalization.UserText, TextWrapping = TextWrapping.Wrap });
                    args.Cancel = true;
                }
                subtitleStatus.Text = result;
                managedSubtitleTools = settings.Subtitles.Hardware == "custom" ? null
                    : SubtitleToolInstaller.FindInstalled(settings.Subtitles.Hardware, ffmpegPath);
                refreshSubtitleActions?.Invoke();
                refreshPostProductionStorage?.Invoke();
            }
            finally
            {
                removing = false;
                deferral.Complete();
            }
        };
        await ShowModalAsync(dialog);
    }

    private static string ReadFolderSize(string path, CancellationToken token)
    {
        var folder = new DirectoryInfo(path);
        try { if (folder.Attributes == (FileAttributes)(-1)) return "Folder not created"; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return "Folder not created"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { return "Size unavailable"; }

        try
        {
            long total = 0;
            var options = new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false, RecurseSubdirectories = true
            };
            foreach (var file in folder.EnumerateFiles("*", options))
            {
                token.ThrowIfCancellationRequested();
                total += file.Length;
            }
            return total >= 1L << 30 ? $"{total / (double)(1L << 30):0.##} GiB"
                : total >= 1L << 20 ? $"{total / (double)(1L << 20):0.##} MiB"
                : total >= 1L << 10 ? $"{total / (double)(1L << 10):0.##} KiB" : $"{total} B";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { return "Size unavailable"; }
    }

    private static string OllamaUserModelsDirectory()
    {
        var configured = Environment.GetEnvironmentVariable("OLLAMA_MODELS");
        return !string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured) ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models");
    }

    private async Task CheckPostProductionHardwareAsync(string modelPath, string whisperPath, string ffmpegPath)
    {
        var prefs = settings.Subtitles;
        string hardware = prefs.Hardware;
        var body = Column(7);
        var status = Text("Checking the selected tools…");
        body.Children.Add(status);
        var dialog = Dialog("Check hardware", body, "Close", "");
        var showing = ShowModalAsync(dialog);
        bool driver = await Task.Run(() => SubtitleGpu.Available(hardware));
        if (closed || showing.IsCompleted) return;
        status.Visibility = Visibility.Collapsed;
        string T(string key) => localization.Text(key);
        body.Children.Add(Text($"{T("System RAM")} · {OllamaSubtitleTranslation.SystemMemoryBudget / (double)(1L << 30):0.#} GiB"));
        string backend = hardware == "cuda" ? "CUDA" : hardware is "amd" or "intel" ? "Vulkan" : hardware == "cpu" ? "CPU" : T("Existing tools");
        bool speechReady = hardware == "custom"
            ? File.Exists(modelPath) && (ffmpegPath.Length == 0 || File.Exists(ffmpegPath))
                && (prefs.Engine != "whisper.cpp" || whisperPath.Length == 0 || File.Exists(whisperPath))
            : SubtitleToolInstaller.FindInstalled(hardware, ffmpegPath) is not null;
        body.Children.Add(Text($"{backend} · {T(driver ? "Backend detected" : "Backend unavailable")}"));
        body.Children.Add(Text(T(hardware == "custom"
            ? speechReady ? "Configured paths found. Tools on PATH are checked during processing." : "Check the configured speech tool and model paths."
            : speechReady ? "Speech tools and model are installed." : "Speech tools or model are missing.")));
        foreach (var (label, path) in new[] { ("Studio Controls data", LocalSettings.DirectoryPath), ("Ollama models for this user", OllamaUserModelsDirectory()) })
        {
            var root = Path.GetPathRoot(path);
            if (root is null) continue;
            try
            {
                var disk = new DriveInfo(root);
                if (disk.IsReady) body.Children.Add(Text($"{T(label)} · {disk.AvailableFreeSpace / (double)(1L << 30):0.#} GiB {T("free")}"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        if (prefs.TranslationMode == "ollama")
        {
            var option = OllamaSubtitleTranslation.ModelOptions.FirstOrDefault(item => item.Tag == prefs.OllamaModel);
            body.Children.Add(Text(prefs.OllamaModel + " · " + T(option is null ? "Custom models must already be installed in Ollama."
                : OllamaSubtitleTranslation.FitsHost(option) ? "Suitable for this computer's RAM." : "This model exceeds the recommended RAM budget.")));
        }
        body.Children.Add(Text(T("This checks installed tools and RAM. Actual GPU memory use depends on Ollama and your driver.")));
        await showing;
    }
}
