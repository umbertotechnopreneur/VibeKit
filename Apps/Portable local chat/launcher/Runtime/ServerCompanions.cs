using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PortableLocalChat;

// Starts the private worker modes of the same native launcher.
internal sealed partial class ServerCompanions(LauncherContext context)
{
    private string CreativeSessionPath => Path.Combine(context.Root, "temp", "creative-session.json");

    public string? ResolveDocumentFolder(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        return context.ValidateDocumentsFolder(reference);
    }

    public string WriteDocumentConfig(string folder)
    {
        var temp = Directory.CreateDirectory(Path.Combine(context.Root, "temp")).FullName;
        var config = Path.Combine(temp, "documents-mcp.json");
        var worker = LauncherProcess.CreateStartInfo(context.Root);
        ServerRuntime.AddArguments(worker, "document-worker", "--directory", folder);
        File.WriteAllText(config, JsonSerializer.Serialize(new
        {
            mcpServers = new
            {
                documents = new
                {
                    command = worker.FileName,
                    args = worker.ArgumentList.ToArray()
                }
            }
        }));
        return config;
    }

    public string? TryStartCreative(PortableSettings settings, string backend, Process chat, CancellationToken token)
    {
        try
        {
            using var existing = OpenCreativeProcess(out _);
            if (existing is not null) return "An image worker is already running for this kit.";
            var model = settings.CreativeModel;
            if (!SetupInventory.GetCreativeModel(context.Root, backend, model).IsPresent)
                return "Chat is running. Open Setup to find the missing creative model files.";

            token.ThrowIfCancellationRequested();
            var info = LauncherProcess.CreateStartInfo(context.Root);
            ServerRuntime.AddArguments(info, "internal-images", "--root", context.Root,
                "--chat-pid", chat.Id.ToString(CultureInfo.InvariantCulture),
                "--chat-port", settings.Port.ToString(CultureInfo.InvariantCulture), "--backend", backend, "--model", model);
            using var worker = Process.Start(info);
            if (worker is null) return "Chat is running. Windows did not start the image worker.";
            var clock = Stopwatch.StartNew();
            while (!worker.WaitForExit(150))
            {
                using var live = OpenCreativeProcess(out _);
                if (live?.Id == worker.Id) return null;
                if (clock.Elapsed >= TimeSpan.FromSeconds(20))
                    return "Chat is running. The image worker is still starting.";
                token.ThrowIfCancellationRequested();
            }
            return $"Chat is running. The image worker exited with code {worker.ExitCode}. Check its files in Setup.";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or Win32Exception)
        {
            return $"Chat is running. The creative worker could not start. {ex.Message}";
        }
    }

    public void StopCreative(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var worker = OpenCreativeProcess(out var session);
        if (worker is null || session is null) return;
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        try
        {
            using var signal = EventWaitHandle.OpenExisting(session.Stop);
            signal.Set();
        }
        catch (WaitHandleCannotBeOpenedException) when (worker.HasExited) { return; }
        if (!worker.WaitForExit(15000))
            throw new InvalidOperationException("The image worker is still stopping. Keep the kit connected.");
    }

    private Process? OpenCreativeProcess(out CreativeSession? session)
    {
        session = null;
        try { session = JsonSerializer.Deserialize<CreativeSession>(File.ReadAllText(CreativeSessionPath)); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
        if (session is null || string.IsNullOrWhiteSpace(session.Stop) || !StopEventPattern().IsMatch(session.Stop))
            return null;

        var worker = ServerRuntime.FindProcess(session.Pid);
        if (worker is null) return null;
        if (ServerRuntime.TryReadIdentity(worker, out var identity) &&
            ServerRuntime.PathEquals(identity.Executable, LauncherProcess.Executable) &&
            identity.StartedUtc.Ticks == session.Birth)
            return worker;

        worker.Dispose();
        return null;
    }

    [GeneratedRegex(@"\ALocal\\PortableCreative-[a-f0-9]{32}\z")]
    private static partial Regex StopEventPattern();

    private sealed record CreativeSession(
        [property: JsonPropertyName("pid")] int Pid,
        [property: JsonPropertyName("birth")] long Birth,
        [property: JsonPropertyName("stop")] string Stop);
}
