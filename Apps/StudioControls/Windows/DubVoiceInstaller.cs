using System.Runtime.InteropServices;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

internal sealed record InstalledDubVoice(string Python, string Model, string Preview);

internal static class DubVoiceInstaller
{
    internal const long QwenMemoryLimit = 12L * 1024 * 1024 * 1024;
    private const string Error = "Could not prepare the dubbing voice. Check the connection, free space and the NVIDIA driver for Qwen.";
    internal static string Root => Path.Combine(LocalSettings.DirectoryPath, "DubbingTools");

    private static string ProfileDirectory(string profile) => Path.Combine(Root, profile switch
    {
        "piper" => "piper-1.9.0-v1",
        "kokoro" => "kokoro-0.6.1-v1",
        "qwen" => "qwen-1.7b-cu128-v1",
        _ => throw new ArgumentOutOfRangeException(nameof(profile))
    });

    internal static InstalledDubVoice? Find(string profile)
    {
        if (profile == "custom") return null;
        string directory = ProfileDirectory(profile);
        string python = Path.Combine(directory, "python.exe");
        string model = Path.Combine(directory, "model");
        string[] expected = profile switch
        {
            "piper" => ["en_US-lessac-medium.onnx", "en_US-lessac-medium.onnx.json"],
            "kokoro" => ["kokoro-v1.0.onnx", "voices-v1.0.bin"],
            _ => ["model.safetensors", "config.json", "speech_tokenizer/model.safetensors"]
        };
        return File.Exists(Path.Combine(directory, ".ready")) && File.Exists(python) &&
               expected.Select(name => new FileInfo(Path.Combine(model, name))).All(file => file.Exists && file.Length > 0)
            ? new(python, model, Path.Combine(directory, "preview.wav")) : null;
    }

    internal static async Task InstallAsync(string profile, IProgress<string> phase, CancellationToken token,
        IProgress<FileDownloadProgress>? downloads = null)
    {
        if (RuntimeInformation.OSArchitecture != Architecture.X64)
            throw new SubtitleExtractionException("Managed dubbing profiles require 64-bit Windows on x64.");
        if (Find(profile) is not null) return;
        string destination = ProfileDirectory(profile);
        Directory.CreateDirectory(Root);
        string stage = Path.Combine(Root, ".setup-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var gate = new FileStream(Path.Combine(Root, "setup.lock"),
                FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            if (Find(profile) is not null) return;
            Directory.CreateDirectory(stage);
            phase.Report("Downloading private Python for dubbing…");
            await SubtitleTranslation.StageEmbeddedPythonAsync(stage, Error, token, downloads).ConfigureAwait(false);
            phase.Report(profile == "qwen"
                ? "Preparing PyTorch CUDA and the Qwen voice model…"
                : "Downloading the speech engine and the English voice…");
            await SubtitleTranscriber.RunAsync(Path.Combine(stage, "python.exe"),
                ["-I", Path.Combine(AppContext.BaseDirectory, "DubVoiceSetup.py"), profile], stage, Error, token,
                phase: phase, downloads: downloads, workerMemoryLimit: profile == "qwen" ? QwenMemoryLimit : null)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!File.Exists(Path.Combine(stage, ".ready"))) throw new SubtitleExtractionException(Error);
            if (Directory.Exists(destination))
            {
                string previous = stage + "-previous";
                Directory.Move(destination, previous);
                try { Directory.Move(stage, destination); }
                catch { Directory.Move(previous, destination); throw; }
                Clean(previous);
            }
            else Directory.Move(stage, destination);
        }
        catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException
                                      || error is OperationCanceledException && !token.IsCancellationRequested)
        { throw new SubtitleExtractionException(Error); }
        finally { Clean(stage); }
    }

    private static void Clean(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Diagnostics.Record("dub.setup.cleanup", error); }
    }
}
