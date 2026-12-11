using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

internal sealed record SubtitleRequest(string MediaPath, string EnginePath, string ModelPath, string FfmpegPath,
    string Language, string Format, string Engine = "whisper.cpp", int AudioTrack = 1, string Accelerator = "auto");

internal sealed class SubtitleExtractionException(string code) : Exception(code)
{
    public string Code => Message;
}

internal static class SubtitleTranscriber
{
    internal const string RecognitionError = "Speech recognition failed. Check the model and spoken language.";
    internal const string AudioError = "FFmpeg could not read the selected audio track. Check the recording and track number.";
    private const string EngineError = "Install whisper.cpp or select whisper-cli.exe in the local tools settings.";
    private const string FfmpegError = "Install FFmpeg or select ffmpeg.exe in the local tools settings.";
    private const string ModelError = "Select a local whisper.cpp GGML model.";
    private const string EmptyError = "No timed speech was found. Check the recording and spoken language.";
    private const string OutputError = "Could not save the subtitles. Check free space and write access to the recording folder.";

    public static async Task<string> ExtractAsync(SubtitleRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string media = ExistingFile(request.MediaPath, "Choose an existing recording file.");
        // Keep the no-writer lease through both decoding and publication of the original transcript.
        using var recording = ClosedRecording.Open(media);
        if (request.AudioTrack is < 1 or > 6) throw new SubtitleExtractionException(AudioError);
        string model = ExistingFile(request.ModelPath, ModelError);
        string ffmpeg = ResolveTool(request.FfmpegPath, "ffmpeg.exe", FfmpegError);
        string language = request.Language.Trim().ToLowerInvariant();
        string format = request.Format.Trim().ToLowerInvariant();
        if (format is not ("srt" or "vtt") || (language != "auto" && !Regex.IsMatch(language, @"\A[a-z]{2,3}\z")))
            throw new SubtitleExtractionException(RecognitionError);

        bool standalone = request.Engine switch
        {
            "whisper.cpp" => true,
            "ffmpeg-whisper" => false,
            _ => throw new SubtitleExtractionException(RecognitionError)
        };
        string engine = standalone ? ResolveTool(request.EnginePath, "whisper-cli.exe", EngineError) : "";
        if (request.Accelerator is not ("auto" or "cpu" or "amd" or "intel" or "cuda")
            || (!standalone && request.Accelerator != "auto"))
            throw new SubtitleExtractionException(SubtitleGpu.Error);

        DirectoryInfo? temporaryDirectory = null;
        try
        {
            temporaryDirectory = Directory.CreateTempSubdirectory("StudioControls-subtitles-");
            string workingDirectory = temporaryDirectory.FullName;
            string transcript = standalone
                ? await ExtractWithWhisperCliAsync(ffmpeg, engine, model, media, language, format, workingDirectory, request.AudioTrack, request.Accelerator, token).ConfigureAwait(false)
                : await FfmpegWhisperEngine.ExtractAsync(ffmpeg, model, media, language, format, workingDirectory, request.AudioTrack, token).ConfigureAwait(false);

            if (!File.Exists(transcript)) throw new SubtitleExtractionException(RecognitionError);
            if (!await HasSubtitleTextAsync(transcript, token).ConfigureAwait(false))
                throw new SubtitleExtractionException(EmptyError);
            return await PublishAsync(transcript, media, language, format, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new SubtitleExtractionException(OutputError);
        }
        finally
        {
            if (temporaryDirectory != null) TryClean(() => temporaryDirectory.Delete(recursive: true));
        }
    }

    private static async Task<string> ExtractWithWhisperCliAsync(string ffmpeg, string engine, string model,
        string media, string language, string format, string directory, int audioTrack, string accelerator, CancellationToken token)
    {
        const string audio = "speech.wav";
        await RunAsync(ffmpeg, ["-nostdin", "-v", "error", "-protocol_whitelist", "file", "-i", media,
            "-map", "0:a:" + (audioTrack - 1).ToString(CultureInfo.InvariantCulture), "-af", "aresample=async=1:first_pts=0",
            "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", audio],
            directory, AudioError, token).ConfigureAwait(false);
        List<string> arguments = ["-m", model, "-l", language, "-f", audio, "-o" + format, "-of", "transcript"];
        if (accelerator == "cpu") arguments.Add("--no-gpu");
        SubtitleGpu? gpu = accelerator is "amd" or "intel" or "cuda" ? new(accelerator) : null;
        await RunAsync(engine, arguments, directory, gpu is null ? RecognitionError : SubtitleGpu.Error, token, gpu).ConfigureAwait(false);
        return Path.Combine(directory, "transcript." + format);
    }

    private static string ExistingFile(string path, string message)
    {
        if (!File.Exists(path)) throw new SubtitleExtractionException(message);
        return Path.GetFullPath(path);
    }

    internal static string ResolveTool(string configured, string name, string message)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            string path = ExistingFile(configured, message);
            if (!Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                throw new SubtitleExtractionException(message);
            return path;
        }
        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string directory = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            string path = Path.Combine(directory, name);
            if (File.Exists(path)) return path;
        }
        throw new SubtitleExtractionException(message);
    }

    internal static async Task RunAsync(string executable, IEnumerable<string> arguments, string workingDirectory,
        string failureMessage, CancellationToken token, SubtitleGpu? gpu = null,
        IProgress<int>? progress = null, IProgress<string>? phase = null, IProgress<FileDownloadProgress>? downloads = null,
        long? workerMemoryLimit = null)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        gpu?.Configure(start);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception) { throw new SubtitleExtractionException(failureMessage); }

        using var workerMemory = workerMemoryLimit is long limit && !process.HasExited
            ? Program.MemoryWatchdog?.MonitorWorker(process, limit) : null;
        process.StandardInput.Close();
        // Both tools can write transcript text to their console. Drain it without retaining it.
        var output = progress is null && phase is null && downloads is null
            ? process.StandardOutput.BaseStream.CopyToAsync(Stream.Null)
            : ReadProgressAsync(process.StandardOutput, progress, phase, downloads);
        var errors = gpu?.ReadStatusAsync(process) ?? process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using var registration = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* Process has already exited. */ }
            catch (Win32Exception e) { Diagnostics.Record("subtitles.process.cancel", e); }
        });
        await Task.WhenAll(output, errors, process.WaitForExitAsync()).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (workerMemory?.Exceeded == true)
            throw new SubtitleExtractionException("Qwen exceeded its memory limit. The voice operation was stopped.");
        if (process.ExitCode != 0) throw new SubtitleExtractionException(failureMessage);
        gpu?.RequireSuccess();
    }

    private static async Task ReadProgressAsync(StreamReader stdout, IProgress<int>? progress, IProgress<string>? phase,
        IProgress<FileDownloadProgress>? downloads)
    {
        const string prefix = "STUDIO_PROGRESS ";
        while (await stdout.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith("{\"download\":", StringComparison.Ordinal) ||
                line.StartsWith("{\"status\":", StringComparison.Ordinal))
            {
                try
                {
                    using var packet = JsonDocument.Parse(line);
                    if (packet.RootElement.TryGetProperty("download", out var snapshot) &&
                        snapshot.Deserialize<FileDownloadProgress>(SettingsStore.JsonOptions) is { } file)
                        downloads?.Report(file);
                    if (packet.RootElement.TryGetProperty("status", out var status) && status.GetString() is { } message)
                        phase?.Report(message);
                }
                catch (JsonException) { }
                continue;
            }
            if (line.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(line.AsSpan(prefix.Length), out int value) && value is >= -1 and <= 100)
                progress?.Report(value);
            string? label = line switch
            {
                "STUDIO_PHASE runtime" => "Installing the voice runtime…",
                "STUDIO_PHASE cuda" => "Installing PyTorch CUDA and checking the NVIDIA GPU…",
                "STUDIO_PHASE model" => "Downloading the voice model…",
                "STUDIO_PHASE verify" => "Checking the installed voice model…",
                _ => null
            };
            if (label is not null) phase?.Report(label);
        }
    }

    private static async Task<bool> HasSubtitleTextAsync(string file, CancellationToken token)
    {
        const string time = @"(?:\d+:)?\d{2}:\d{2}[,.]\d{3}";
        bool inCue = false;
        await foreach (string line in File.ReadLinesAsync(file, token).ConfigureAwait(false))
        {
            string text = line.Trim();
            if (text.Length == 0) inCue = false;
            else if (Regex.IsMatch(text, "^" + time + @"\s+-->\s+" + time)) inCue = true;
            else if (inCue && !text.Equals("[BLANK_AUDIO]", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static async Task<string> PublishAsync(string transcript, string media, string language, string format,
        CancellationToken token)
    {
        string folder = Path.GetDirectoryName(media)!;
        string stem = Path.GetFileNameWithoutExtension(media);
        if (language != "auto") stem += "." + language;
        // Stage on the destination volume so exposing the finished subtitle file is a single rename.
        string staging = Path.Combine(folder, $".studio-subtitles-{Guid.NewGuid():N}.tmp");
        var destination = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            await using (destination)
            await using (FileStream source = File.OpenRead(transcript))
                await source.CopyToAsync(destination, token).ConfigureAwait(false);

            for (int version = 1; ; version++)
            {
                token.ThrowIfCancellationRequested();
                string suffix = version == 1 ? "" : $" ({version})";
                string path = Path.Combine(folder, stem + suffix + "." + format);
                try { File.Move(staging, path); return path; }
                catch (IOException) when (File.Exists(path)) { /* Keep every existing subtitle file. */ }
            }
        }
        finally { TryClean(() => File.Delete(staging)); }
    }

    private static void TryClean(Action cleanup)
    {
        try { cleanup(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Record("subtitles.cleanup", error);
        }
    }
}
