using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

internal sealed record InstalledSubtitleTools(string EnginePath, string FfmpegPath, string ModelPath);

internal static class SubtitleToolInstaller
{
    private const string DownloadError = "The tools could not be downloaded. Check your internet connection and try again.";
    private const string IntegrityError = "The download did not pass verification. Try installing the tools again.";
    private const string StorageError = "Could not install the tools. Check free space and write access to your user folder.";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(30) };

    // The SHA-256 and size are the publisher's GitHub release-asset digest or Hugging Face LFS object ID.
    // Keep versions explicit: all profiles share one model, one decoder and, for Intel/AMD, one Vulkan build.
    private sealed record Asset(string DirectoryName, string FileName, string Url, string Sha256, long Size, string ArchiveEntry = "");
    private static readonly Asset Cpu = new("whisper-b5907-cpu", "whisper-cli.exe",
        "https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-x64.zip",
        "ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b", 9168428, "Release/whisper-cli.exe");
    private static readonly Asset Cuda = new("whisper-b5907-cuda12", "whisper-cli.exe",
        "https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-win-cuda-12.4.0-x64.zip",
        "34f872ce724ca1ff0a4afca481853e5ee74250f8cb22153e499f953562846039", 735571214, "Release/whisper-cli.exe");
    private static readonly Asset Vulkan = new("whisper-1.8.4-vulkan", "whisper-cli.exe",
        "https://github.com/lemonade-sdk/whisper.cpp-rocm/releases/download/v1.8.4/whisper-v1.8.4-windows-vulkan-x64.zip",
        "e0d20a0f92e31b98adc0faf71172efc810b701e6391a9d858ca045bff26f77cd", 21203995, "whisper-cli.exe");
    private static readonly Asset Ffmpeg = new("ffmpeg-9.1-with-probe", "ffmpeg.exe",
        "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip",
        "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd", 119467219, "ffmpeg-9.1-essentials_build/bin/ffmpeg.exe");
    private static readonly Asset Model = new("model-base-422f1ae4", "ggml-base-q5_1.bin",
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base-q5_1.bin",
        "422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898", 59707625);

    internal static string Root => Path.Combine(LocalSettings.DirectoryPath, "SubtitleTools");

    private static Asset EngineFor(string accelerator) => accelerator switch
    {
        "cpu" => Cpu, "amd" or "intel" => Vulkan, "cuda" => Cuda,
        _ => throw new SubtitleExtractionException(SubtitleTranscriber.RecognitionError)
    };

    private static string PathFor(Asset asset) => Path.Combine(Root, asset.DirectoryName, asset.FileName);
    private static bool Ready(Asset asset)
    {
        string directory = Path.Combine(Root, asset.DirectoryName);
        if (!File.Exists(PathFor(asset)) || !File.Exists(Path.Combine(directory, ".complete"))) return false;
        if (asset == Model) return new FileInfo(PathFor(asset)).Length == Model.Size;
        if (asset == Ffmpeg) return File.Exists(Path.Combine(directory, "ffprobe.exe"));
        string[] runtime = asset == Cuda ? ["ggml-cuda.dll", "cublas64_12.dll", "cublasLt64_12.dll", "cudart64_12.dll", "ggml-cpu-x64.dll"]
            : asset == Vulkan ? ["ggml-vulkan.dll", "ggml-cpu.dll"] : ["ggml-cpu-x64.dll"];
        return runtime.Append("ggml-base.dll").Append("ggml.dll").Append("whisper.dll")
            .All(name => File.Exists(Path.Combine(directory, name)));
    }

    private static string? ExistingDecoder(string? configured)
    {
        if (Ready(Ffmpeg)) return PathFor(Ffmpeg);
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)
            && Path.GetFileName(configured).Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
            return Path.GetFullPath(configured);
        foreach (string item in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string directory = item.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            string path = Path.Combine(directory, "ffmpeg.exe");
            if (File.Exists(path)) return path;
        }
        // Previous speech-only installations did not extract FFprobe.
        string legacy = Path.Combine(Root, "ffmpeg-9.1");
        string executable = Path.Combine(legacy, "ffmpeg.exe");
        return File.Exists(Path.Combine(legacy, ".complete")) && File.Exists(executable) ? executable : null;
    }

    public static InstalledSubtitleTools? FindInstalled(string accelerator, string? ffmpegPath = null)
    {
        Asset engine = EngineFor(accelerator);
        string? ffmpeg = ExistingDecoder(ffmpegPath);
        string? model = ExistingModel();
        return Ready(engine) && model != null && ffmpeg != null ? new(PathFor(engine), ffmpeg, model) : null;
    }

    private static string? ExistingModel()
    {
        if (Ready(Model)) return PathFor(Model);
        var file = new FileInfo(Path.Combine(LocalSettings.DirectoryPath, "models", Model.FileName));
        return file.Exists && file.Length == Model.Size ? file.FullName : null;
    }

    public static async Task<InstalledSubtitleTools> InstallAsync(string accelerator, CancellationToken token,
        string? ffmpegPath = null, IProgress<FileDownloadProgress>? downloads = null)
    {
        if (RuntimeInformation.OSArchitecture != Architecture.X64)
            throw new SubtitleExtractionException("The managed subtitle tools require 64-bit Windows on an x64 processor.");
        Asset engine = EngineFor(accelerator);
        try
        {
            Directory.CreateDirectory(Root);
            // Other profiles and app instances reuse successfully published components.
            using var installLock = await LockAsync(token).ConfigureAwait(false);
            string? ffmpeg = ExistingDecoder(ffmpegPath);
            string? model = ExistingModel();
            if (model != null && !Ready(Model))
            {
                await using var existing = File.OpenRead(model);
                string digest = Convert.ToHexString(await SHA256.HashDataAsync(existing, token).ConfigureAwait(false));
                if (!digest.Equals(Model.Sha256, StringComparison.OrdinalIgnoreCase)) model = null;
            }
            var packages = new List<Asset> { engine };
            if (ffmpeg is null) packages.Add(Ffmpeg);
            if (model is null) packages.Add(Model);
            foreach (Asset asset in packages.Where(asset => !Ready(asset)))
            {
                token.ThrowIfCancellationRequested();
                await InstallAssetAsync(asset, token, downloads).ConfigureAwait(false);
            }
            return new(PathFor(engine), ffmpeg ?? PathFor(Ffmpeg), model ?? PathFor(Model));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new SubtitleExtractionException(DownloadError); }
        catch (HttpRequestException) { throw new SubtitleExtractionException(DownloadError); }
        catch (InvalidDataException) { throw new SubtitleExtractionException(IntegrityError); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new SubtitleExtractionException(StorageError); }
    }

    private static async Task<FileStream> LockAsync(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(Path.Combine(Root, ".install.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None); }
            catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33)
            { await Task.Delay(300, token).ConfigureAwait(false); }
        }
    }

    internal static async Task<string> InstallDubbingDecoderAsync(string configured, CancellationToken token,
        IProgress<FileDownloadProgress>? downloads = null)
    {
        string? decoder = ExistingDecoder(configured);
        if (decoder is not null && File.Exists(Path.Combine(Path.GetDirectoryName(decoder)!, "ffprobe.exe"))) return decoder;
        Directory.CreateDirectory(Root);
        using var installLock = await LockAsync(token).ConfigureAwait(false);
        if (!Ready(Ffmpeg))
            await InstallAssetAsync(Ffmpeg, token, downloads).ConfigureAwait(false);
        return PathFor(Ffmpeg);
    }

    internal static string? FindDubbingDecoder(string configured)
    {
        string? decoder = ExistingDecoder(configured);
        return decoder is not null && File.Exists(Path.Combine(Path.GetDirectoryName(decoder)!, "ffprobe.exe"))
            ? decoder : null;
    }

    private static async Task InstallAssetAsync(Asset asset, CancellationToken token,
        IProgress<FileDownloadProgress>? downloads)
    {
        string staging = Path.Combine(Root, ".install-" + Guid.NewGuid().ToString("N"));
        string payload = Path.Combine(staging, "payload");
        Directory.CreateDirectory(payload);
        try
        {
            string download = asset.ArchiveEntry.Length == 0 ? Path.Combine(payload, asset.FileName) : Path.Combine(staging, "download.zip");
            await DownloadAsync(asset, download, token,
                new DownloadProgressReporter(Path.GetFileName(new Uri(asset.Url).AbsolutePath), downloads)).ConfigureAwait(false);
            if (asset.ArchiveEntry.Length != 0) await UnpackAsync(asset, download, payload, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(payload, ".complete"), asset.Sha256, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string destination = Path.Combine(Root, asset.DirectoryName);
            if (Directory.Exists(destination))
            {
                // A previous installation was modified or left incomplete. Restore it if replacing it fails.
                string previous = Path.Combine(staging, "previous");
                Directory.Move(destination, previous);
                try { Directory.Move(payload, destination); }
                catch { Directory.Move(previous, destination); throw; }
            }
            else Directory.Move(payload, destination);
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Diagnostics.Record("subtitles.install.cleanup", error); }
        }
    }

    private static async Task DownloadAsync(Asset asset, string destination, CancellationToken token,
        DownloadProgressReporter files)
    {
        using var response = await Client.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[131072];
        long size = 0;
        int count;
        files.Update(0, asset.Size);
        while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            size += count;
            if (size > asset.Size) throw new SubtitleExtractionException(IntegrityError);
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            files.Update(size, asset.Size);
        }
        if (size != asset.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new SubtitleExtractionException(IntegrityError);
        files.Update(size, asset.Size, complete: true);
    }

    private static async Task UnpackAsync(Asset asset, string path, string payload, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(path);
        if (zip.GetEntry(asset.ArchiveEntry) == null) throw new SubtitleExtractionException(IntegrityError);
        string prefix = asset.ArchiveEntry[..^asset.FileName.Length];
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            bool library = entry.FullName == prefix + entry.Name && entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            bool license = entry.Name.Equals("LICENSE", StringComparison.OrdinalIgnoreCase);
            bool probe = asset == Ffmpeg && entry.FullName == prefix + "ffprobe.exe";
            if (!library && !license && !probe && entry.FullName != asset.ArchiveEntry) continue;
            if (entry.Name.Length == 0 || entry.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new SubtitleExtractionException(IntegrityError);
            await using var input = entry.Open();
            await using var output = new FileStream(Path.Combine(payload, entry.Name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(output, token).ConfigureAwait(false);
        }
    }
}
