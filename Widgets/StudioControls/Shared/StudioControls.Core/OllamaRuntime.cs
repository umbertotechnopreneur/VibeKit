using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace VibeKit.StudioControls.Core;

internal sealed class OllamaRuntime : IAsyncDisposable
{
    private static readonly HttpClient Downloads = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly SemaphoreSlim Installation = new(1);
    internal HttpClient Client { get; }
    private Process? ownedServer;
    private OllamaRuntime(int port) => Client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = Timeout.InfiniteTimeSpan };

    internal static async Task<OllamaRuntime> OpenAsync(bool install, IProgress<string>? progress, CancellationToken token)
    {
        var existing = new OllamaRuntime(11434);
        if (await existing.IsReadyAsync(token).ConfigureAwait(false)) return existing;
        await existing.DisposeAsync();
        string binary = await LocateAsync(install, progress, token).ConfigureAwait(false);
        int port;
        using (var portProbe = new TcpListener(IPAddress.Loopback, 0))
        {
            portProbe.Start();
            port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        }
        var session = new OllamaRuntime(port);
        try
        {
            var start = new ProcessStartInfo(binary, "serve") { UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(binary)!, RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["OLLAMA_HOST"] = $"127.0.0.1:{port}";
            start.Environment["OLLAMA_NO_CLOUD"] = "1";
            var server = session.ownedServer = Process.Start(start) ?? throw new IOException();
            server.BeginOutputReadLine(); server.BeginErrorReadLine();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            while (!await session.IsReadyAsync(deadline.Token).ConfigureAwait(false))
            {
                if (server.HasExited) throw new IOException();
                await Task.Delay(200, deadline.Token).ConfigureAwait(false);
            }
            return session;
        }
        catch { await session.DisposeAsync(); throw; }
    }

    private async Task<bool> IsReadyAsync(CancellationToken token)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(token);
        probe.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var response = await Client.GetAsync("api/version", probe.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(probe.Token).ConfigureAwait(false));
            return json.RootElement.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is OperationCanceledException && !token.IsCancellationRequested)
        { return false; }
    }

    private static async Task<string> LocateAsync(bool install, IProgress<string>? progress, CancellationToken token)
    {
        bool windows = OperatingSystem.IsWindows();
        string command = windows ? "ollama.exe" : "ollama";
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(p => p.Trim('"'));
        string userData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        if (windows) dirs = dirs.Prepend(Path.Combine(userData, "Programs", "Ollama"));
        foreach (string dir in dirs.Where(Path.IsPathFullyQualified))
            if (File.Exists(Path.Combine(dir, command))) return Path.Combine(dir, command);

        const string version = "v0.40.19";
        var (asset, digest, size, binary) = (windows, OperatingSystem.IsLinux(), RuntimeInformation.ProcessArchitecture) switch
        {
            (true, _, Architecture.X64) => ("ollama-windows-amd64.zip", "0114b9f103d783b96f14390cf7f11d0fa360040b3ee9941f370fdee503cca308", 1718318809L, command),
            (_, true, Architecture.X64) => ("ollama-linux-amd64.tar.zst", "8eb99f9dd91c82f4c51a2c891415bfbdf07bd43f627d82514c47dfd613d2070f", 1649689331L, "bin/ollama"),
            (_, true, Architecture.Arm64) => ("ollama-linux-arm64.tar.zst", "29e1dd8826628d73c49655b497c70cb3f3c40f7d0d43ca8f8a150a4e6e4dbc72", 1705316386L, "bin/ollama"),
            _ => throw new PlatformNotSupportedException()
        };
        string root = Path.Combine(userData, "VibeKit", "StudioControls", "tools", "ollama");
        string destination = Path.Combine(root, version);
        string path = Path.Combine(destination, binary);
        if (File.Exists(path)) return path;
        if (!install) throw new OllamaSubtitleException(OllamaSubtitleTranslation.NotInstalled);
        await Installation.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (File.Exists(path)) return path;
            progress?.Report("Downloading the local Ollama engine…");
            string stage = Path.Combine(root, ".install-" + Guid.NewGuid().ToString("N"));
            string payload = Path.Combine(stage, "payload");
            Directory.CreateDirectory(payload);
            try
            {
                string archive = Path.Combine(stage, asset);
                using var response = await Downloads.GetAsync("https://github.com/ollama/ollama/releases/download/" + version + "/" + asset,
                    HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
                await using (var file = File.Create(archive))
                {
                    byte[] buffer = new byte[128 * 1024];
                    int count;
                    while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        if (file.Position + count > size) throw new InvalidDataException();
                        await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                        hash.AppendData(buffer, 0, count);
                    }
                    if (file.Length != size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(digest, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException();
                }
                if (windows) await ZipFile.ExtractToDirectoryAsync(archive, payload, token).ConfigureAwait(false);
                else
                {
                    var start = new ProcessStartInfo("tar") { UseShellExecute = false };
                    foreach (var arg in new[] { "--no-same-owner", "--no-same-permissions", "-xf", archive, "-C", payload }) start.ArgumentList.Add(arg);
                    using var tar = Process.Start(start) ?? throw new IOException();
                    try { await tar.WaitForExitAsync(token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { await StopAsync(tar); throw; }
                    if (tar.ExitCode != 0) throw new IOException();
                }
                if (!File.Exists(Path.Combine(payload, binary))) throw new InvalidDataException();
                token.ThrowIfCancellationRequested();
                try { Directory.Move(payload, destination); }
                catch (IOException) when (File.Exists(path)) { }
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            return path;
        }
        finally { Installation.Release(); }
    }

    private static async Task StopAsync(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        await process.WaitForExitAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        if (ownedServer is { } server)
        {
            using (server) await StopAsync(server).ConfigureAwait(false);
            ownedServer = null;
        }
    }
}
