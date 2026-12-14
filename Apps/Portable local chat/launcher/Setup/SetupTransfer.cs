using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace PortableLocalChat;

internal sealed record DownloadAsset(string FileName, string Url, long Bytes, string Sha256, string? Target = null);
internal enum SetupStageKind { Creative, Component }

internal static class SetupTransfer
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public static async Task<string> DownloadAsync(
        string root, string name, string url, long bytes, string sha256,
        Action<string> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (bytes <= 0 || sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
            throw new ArgumentException("The download requires a pinned size and SHA-256 digest.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Downloads require an HTTPS URL.");
        var path = ResumePath(root, name, sha256);
        AssertOrdinaryPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        await using var output = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (output.Length > bytes)
            output.SetLength(0);
        if (output.Length < bytes)
        {
            EnsureFreeSpace(path, bytes - output.Length);
            await AppendAsync(output, name, url, bytes, progress, cancellationToken);
        }
        if (output.Length != bytes)
            throw new EndOfStreamException($"The transfer ended before {name} finished. Retry to resume.");

        progress($"Verifying SHA-256 for {name}");
        output.Position = 0;
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(output, cancellationToken));
        if (!digest.Equals(sha256, StringComparison.OrdinalIgnoreCase))
        {
            output.SetLength(0);
            throw new InvalidDataException($"SHA-256 mismatch for {name}. The invalid download was reset.");
        }
        return path;
    }

    private static string ResumePath(string root, string name, string sha256) =>
        Path.Combine(root, "downloads", ".setup-resume", sha256.ToLowerInvariant() + ".partial" + Path.GetExtension(name));

    private static void EnsureFreeSpace(string path, long bytes)
    {
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        if (drive.AvailableFreeSpace < bytes)
            throw new IOException($"The download needs {bytes / 1048576d:0.##} MiB of free space on {drive.Name}.");
    }

    public static async Task<Dictionary<string, string>> DownloadAndScanAsync(
        string root, IReadOnlyList<DownloadAsset> assets, string defender, Action<string> progress,
        CancellationToken cancellationToken)
    {
        var cached = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var asset in assets)
        {
            var file = await DownloadAsync(root, asset.FileName, asset.Url, asset.Bytes, asset.Sha256, progress, cancellationToken);
            progress($"Scanning {asset.FileName}");
            await ScanAsync(defender, file, cancellationToken);
            cached.Add(asset.FileName, file);
        }
        return cached;
    }

    public static string CreateStage(string root, SetupStageKind kind)
    {
        var downloads = Path.Combine(root, "downloads");
        var stage = Path.Combine(downloads, StagePrefix(kind) + Guid.NewGuid().ToString("N"));
        AssertOrdinaryPath(stage);
        Directory.CreateDirectory(stage);
        return stage;
    }

    public static void DeleteStage(string root, string stage, SetupStageKind kind)
    {
        var path = Path.GetFullPath(stage);
        var downloads = Path.GetFullPath(Path.Combine(root, "downloads"));
        var prefix = StagePrefix(kind);
        var name = Path.GetFileName(path);
        if (!string.Equals(Path.GetDirectoryName(path), downloads, StringComparison.OrdinalIgnoreCase) ||
            !name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[prefix.Length..], "N", out _))
            throw new IOException($"Setup cannot clear an unexpected staging folder at {path}.");
        AssertOrdinaryPath(path);
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    private static string StagePrefix(SetupStageKind kind) => kind switch
    {
        SetupStageKind.Creative => ".creative-stage-",
        SetupStageKind.Component => ".component-stage-",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static async Task AppendAsync(FileStream output, string name, string url, long bytes,
        Action<string> progress, CancellationToken cancellationToken)
    {
        var offset = output.Length;
        progress(offset == 0 ? $"Connecting for {name}" : $"Resuming {name} at {offset / 1048576d:0.#} MiB");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (offset > 0)
            request.Headers.Range = new RangeHeaderValue(offset, null);

        using var headersTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        headersTimeout.CancelAfter(TimeSpan.FromMinutes(3));
        HttpResponseMessage response;
        try
        {
            response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headersTimeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The server did not respond while opening {name}. Retry to resume.");
        }
        using (response)
        {
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException($"The transfer redirected away from HTTPS while opening {name}.");
            var reportedLength = response.Content.Headers.ContentLength;
            var expectedLength = response.StatusCode == HttpStatusCode.PartialContent ? bytes - offset : bytes;
            if (reportedLength.HasValue && reportedLength.Value != expectedLength)
                throw new InvalidDataException($"The server returned an unexpected size for {name}.");
            if (response.StatusCode == HttpStatusCode.OK)
            {
                // Some servers ignore Range. Restart the stream without joining incompatible bytes.
                if (offset > 0)
                    output.SetLength(0);
                offset = 0;
            }
            else if (response.StatusCode != HttpStatusCode.PartialContent
                || response.Content.Headers.ContentRange is not { } range
                || range.From != offset || range.To != bytes - 1 || range.Length != bytes)
            {
                throw new InvalidDataException($"The server returned an unexpected byte range for {name}.");
            }

            output.Position = offset;
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
            var report = Stopwatch.StartNew();
            try
            {
                while (true)
                {
                    idle.CancelAfter(TimeSpan.FromMinutes(5));
                    var count = await input.ReadAsync(buffer.AsMemory(), idle.Token);
                    idle.CancelAfter(Timeout.InfiniteTimeSpan);
                    if (count == 0)
                        break;
                    if (output.Position + count > bytes)
                    {
                        output.SetLength(0);
                        throw new InvalidDataException($"The download exceeded the pinned size for {name}.");
                    }
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                    if (report.ElapsedMilliseconds >= 250 || output.Position == bytes)
                    {
                        var percent = output.Position * 100d / bytes;
                        progress($"Downloading {name}  {percent:0.0}%  {output.Position / 1048576d:0} / {bytes / 1048576d:0} MiB");
                        report.Restart();
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"No download data arrived for five minutes for {name}. Retry to resume.");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    public static FileStream Lock(string root)
    {
        var downloads = Path.Combine(root, "downloads");
        AssertOrdinaryPath(downloads);
        Directory.CreateDirectory(downloads);
        var path = Path.Combine(downloads, ".setup.lock");
        AssertOrdinaryPath(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    public static string FindDefender()
    {
        var platform = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Microsoft", "Windows Defender", "Platform");
        if (Directory.Exists(platform))
        {
            foreach (var folder in Directory.EnumerateDirectories(platform).OrderByDescending(value => value, StringComparer.Ordinal))
            {
                var path = Path.Combine(folder, "MpCmdRun.exe");
                if (File.Exists(path))
                    return path;
            }
        }
        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Windows Defender", "MpCmdRun.exe");
        if (!File.Exists(fallback))
            throw new FileNotFoundException("Microsoft Defender's command-line scanner is required for downloads.");
        return fallback;
    }

    public static async Task ScanAsync(string scanner, string path, CancellationToken cancellationToken)
    {
        var options = new ProcessStartInfo(scanner)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "-Scan", "-ScanType", "3", "-File", path, "-DisableRemediation" })
            options.ArgumentList.Add(argument);
        using var process = Process.Start(options) ?? throw new IOException("Could not start Microsoft Defender.");
        // Drain both pipes so the scanner cannot block on redirected output.
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }

        await Task.WhenAll(stdout, stderr);
        if (process.ExitCode != 0)
            throw new IOException($"Microsoft Defender did not complete a clean scan for {Path.GetFileName(path)}.");
    }

    public static void AssertOrdinaryPath(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"Setup cannot follow a junction or symbolic link at {current}.");
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                // New installation folders are checked before they are created.
            }
        }
    }
}
