using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Text;
using Microsoft.Win32;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace PortableLocalChat;

internal static class LocalPages
{
    private enum Setting { Backend, Port, Context, Alias, GpuLayers, Cache, ModelMemory, Documents, DisableDocuments, Save, Back }
    private sealed record Connection(string Url, string Model);
    private sealed record HardwareInfo(string? Cpu, string? Memory, string Drive, string[] Gpus);
    private sealed record LogPreview(string? Name, string[] Lines, bool Truncated);
    private static readonly string[] CacheTypes = ["f16", "q8_0", "q4_0"];

    public static void Settings(LauncherContext context, CancellationToken token)
    {
        var settings = context.LoadSettings();
        var focused = Setting.Backend;
        string? error = null;
        while (!token.IsCancellationRequested)
        {
            TerminalUi.Begin("Settings", "Applies the next time the server starts.");
            if (error is not null)
                TerminalUi.Notice(error, error: true);
            error = null;
            var fields = Enum.GetValues<Setting>().Where(field =>
                field != Setting.DisableDocuments || settings.DocumentsFolder.Length > 0);
            var choice = TerminalUi.Choose(fields, field => field switch
            {
                Setting.Backend => $"Backend       ‹ {settings.RuntimeBackend.ToUpperInvariant()} ›",
                Setting.Port => $"Port          {settings.Port}",
                Setting.Context => $"Context       {settings.ContextSize:N0} tokens",
                Setting.Alias => $"API model     {settings.ModelAlias}",
                Setting.GpuLayers => $"GPU layers    {settings.GpuLayers}",
                Setting.Cache => $"KV cache      ‹ {settings.CacheType} ›",
                Setting.ModelMemory => $"Model memory  ‹ {(settings.AdaptiveModelMemory ? "Adaptive" : "Keep chat loaded")} ›",
                Setting.Documents => $"Documents     {(settings.DocumentsFolder.Length == 0 ? "Off" : settings.DocumentsFolder)}",
                Setting.DisableDocuments => "Disable document tools",
                Setting.Save => "Save changes",
                _ => "Back"
            }, Setting.Back, field => field switch
            {
                Setting.Backend => "Left or Right changes the inference backend.",
                Setting.Cache => "Left or Right changes the KV cache format.",
                Setting.ModelMemory => "Left or Right controls whether the chat model stays loaded.",
                Setting.Documents => "Choose the folder where document tools can read and save copies.",
                Setting.DisableDocuments => "Turn off document tools at the next server start.",
                _ => null
            }, initial: focused, adjust: (field, direction) => AdjustSetting(settings, field, direction));
            focused = choice == Setting.DisableDocuments ? Setting.Documents : choice;

            try
            {
                switch (choice)
                {
                    case Setting.Back:
                        return;
                    case Setting.Save:
                        context.SaveSettings(settings);
                        return;
                    case Setting.Port:
                        settings.Port = AnsiConsole.Prompt(new TextPrompt<int>(TerminalUi.PromptLabel("Port")).DefaultValue(settings.Port));
                        break;
                    case Setting.Context:
                        settings.ContextSize = AnsiConsole.Prompt(new TextPrompt<int>(TerminalUi.PromptLabel("Context tokens"))
                            .DefaultValue(settings.ContextSize));
                        break;
                    case Setting.Backend:
                    case Setting.Cache:
                    case Setting.ModelMemory:
                        AdjustSetting(settings, choice, 1);
                        break;
                    case Setting.Alias:
                        settings.ModelAlias = Enter("API model name", settings.ModelAlias);
                        break;
                    case Setting.GpuLayers:
                        settings.GpuLayers = Enter("GPU layers (auto, all or a number)", settings.GpuLayers);
                        break;
                    case Setting.Documents:
                        EditDocuments(context, settings);
                        break;
                    case Setting.DisableDocuments:
                        settings.DocumentsFolder = "";
                        break;
                }
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                error = failure.Message;
            }
        }
        token.ThrowIfCancellationRequested();
    }

    private static bool AdjustSetting(PortableSettings settings, Setting field, int direction)
    {
        switch (field)
        {
            case Setting.Backend:
                settings.RuntimeBackend = settings.RuntimeBackend == "cpu" ? "cuda" : "cpu";
                return true;
            case Setting.Cache:
                var index = Array.IndexOf(CacheTypes, settings.CacheType);
                settings.CacheType = CacheTypes[(index + direction + CacheTypes.Length) % CacheTypes.Length];
                return true;
            case Setting.ModelMemory:
                settings.AdaptiveModelMemory = !settings.AdaptiveModelMemory;
                return true;
            default:
                return false;
        }
    }

    public static void Api(PortableSettings settings, ServerStatus status)
    {
        var connection = ApiConnection(settings, status);
        Console.WriteLine($"Base URL: {connection.Url}{Environment.NewLine}Model: {connection.Model}{Environment.NewLine}API key: local");
    }

    private static Connection ApiConnection(PortableSettings settings, ServerStatus status) => new(
        $"http://127.0.0.1:{(status.Running ? status.Port : settings.Port)}/v1",
        status.Running && !string.IsNullOrEmpty(status.ModelAlias) ? status.ModelAlias : settings.ModelAlias);

    public static async Task StatusAndConnectionAsync(
        LauncherContext context, PortableSettings settings, ServerStatus status, CancellationToken token)
    {
        var connection = ApiConnection(settings, status);
        var hardware = await ReadHardwareAsync(context, token);
        var log = ReadRecentLog(context);
        var logOffset = 0;
        var logRows = 1;
        var expanded = false;
        string? feedback = null;

        TerminalUi.Begin("Status and connection");
        var top = TerminalUi.CurrentRow();
        await TerminalUi.RunInteractionAsync(top, async () =>
        {
            void Render()
            {
                var room = Math.Max(1, TerminalUi.ContentRowsFrom(top) - 1);
                var showHardware = !expanded && room >= 8;
                var rows = new List<IRenderable>();
                if (showHardware)
                {
                    rows.Add(InfoRow("Server", status.State.ToString()));
                    rows.Add(InfoRow("CPU", hardware.Cpu));
                    rows.Add(InfoRow("RAM", hardware.Memory));
                    rows.Add(InfoRow("Kit drive", hardware.Drive));
                    var cards = Math.Min(hardware.Gpus.Length, Math.Max(1, room - 11));
                    for (var i = 0; i < cards; i++)
                        rows.Add(InfoRow(i == 0 ? "NVIDIA" : "", hardware.Gpus[i]));
                }
                if (room >= 4)
                {
                    rows.Add(InfoRow("Base URL", connection.Url));
                    rows.Add(InfoRow("Model", connection.Model));
                    if (room >= (showHardware ? 10 : 8))
                        rows.Add(InfoRow("API key", "local (placeholder)"));
                }
                if (showHardware && room >= 12)
                    rows.Add(new Text(""));

                logRows = Math.Max(1, room - rows.Count - 1);
                var lastTop = Math.Max(0, log.Lines.Length - logRows);
                logOffset = Math.Clamp(logOffset, 0, lastTop);
                var first = lastTop - logOffset;
                if (rows.Count + 1 < room)
                {
                    var count = Math.Min(log.Lines.Length, first + logRows);
                    var title = log.Name is null ? "Recent server log" : log.Name;
                    if (count > 0)
                        title += $" · {first + 1}–{count} of {log.Lines.Length}{(log.Truncated ? " (tail)" : "")}";
                    rows.Add(new Text(TerminalUi.Clip(title, TerminalUi.ContentWidth), Style.Parse($"bold {TerminalUi.Primary}")));
                }
                if (log.Lines.Length == 0)
                    rows.Add(InfoRow("", log.Name is null ? "There are no server logs yet." : "No log lines available."));
                else
                    foreach (var line in log.Lines.Skip(first).Take(logRows))
                        rows.Add(new Text(TerminalUi.Clip(line, TerminalUi.ContentWidth), Style.Parse(TerminalUi.Muted)));

                var keys = TerminalUi.ContentWidth >= 70 ? new[]
                {
                    TerminalUi.Key("U", "Copy URL"), TerminalUi.Key("M", "Copy model"),
                    TerminalUi.Key("↑ ↓", "Scroll"), TerminalUi.Key("L", expanded ? "Summary" : "Expand log"),
                    TerminalUi.Key("R", "Refresh"), TerminalUi.Key("Esc", "Back")
                } : new[]
                {
                    TerminalUi.Key("Esc", "Back"), TerminalUi.Key("U", "URL"), TerminalUi.Key("M", "Model"),
                    TerminalUi.Key("↑↓", "Log"), TerminalUi.Key("L", expanded ? "Summary" : "Expand"), TerminalUi.Key("R", "Refresh")
                };
                TerminalUi.DrawInteraction(top, new Rows(rows.Take(room)), string.Join("   ", keys), feedback);
            }

            Render();
            while (true)
            {
                var key = await TerminalUi.ReadKeyAsync(Render, token);
                if (key is null || key.Value.Key == ConsoleKey.Escape)
                    return true;
                try
                {
                    switch (key.Value.Key)
                    {
                        case ConsoleKey.U:
                            Copy(connection.Url);
                            feedback = "Base URL copied.";
                            break;
                        case ConsoleKey.M:
                            Copy(connection.Model);
                            feedback = "Model name copied.";
                            break;
                        case ConsoleKey.UpArrow:
                            logOffset++;
                            break;
                        case ConsoleKey.DownArrow:
                            logOffset--;
                            break;
                        case ConsoleKey.PageUp:
                            logOffset += logRows;
                            break;
                        case ConsoleKey.PageDown:
                            logOffset -= logRows;
                            break;
                        case ConsoleKey.Home:
                            logOffset = log.Lines.Length;
                            break;
                        case ConsoleKey.End:
                            logOffset = 0;
                            break;
                        case ConsoleKey.L:
                            expanded = !expanded;
                            break;
                        case ConsoleKey.R:
                            status = await new ServerRuntime(context).GetStatusAsync(token);
                            connection = ApiConnection(context.LoadSettings(), status);
                            hardware = await ReadHardwareAsync(context, token);
                            log = ReadRecentLog(context);
                            logOffset = 0;
                            feedback = "Status refreshed.";
                            break;
                        default:
                            continue;
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
                {
                    feedback = error.Message;
                }
                Render();
            }
        });
    }

    private static Text InfoRow(string label, string? value)
    {
        var text = label.Length == 0 ? value ?? "—" : label.PadRight(11) + (value ?? "—");
        return new Text(TerminalUi.Clip(text, TerminalUi.ContentWidth), Style.Parse(TerminalUi.Primary));
    }

    private static string Enter(string label, string current) =>
        AnsiConsole.Prompt(new TextPrompt<string>(TerminalUi.PromptLabel(label))
            .DefaultValue(TerminalUi.Escape(current))).Trim();

    private static void EditDocuments(LauncherContext context, PortableSettings settings)
    {
        var prompt = TerminalUi.PromptLabel("Document folder (leave blank to keep current)");
        var path = AnsiConsole.Prompt(new TextPrompt<string>(prompt).AllowEmpty())
            .Trim().Trim('"');
        if (path.Length > 0)
            settings.DocumentsFolder = context.ToKitPath(context.ValidateDocumentsFolder(path));
    }

    internal static void Copy(string value)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "clip.exe"))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            StandardInputEncoding = Encoding.Unicode,
            CreateNoWindow = true
        });
        if (process is null)
            throw new InvalidOperationException("Could not open the Windows clipboard utility.");
        process.StandardInput.Write(value);
        process.StandardInput.Close();
        if (!process.WaitForExit(2000) || process.ExitCode != 0)
            throw new InvalidOperationException("Could not copy to the clipboard.");
    }

    private static async Task<HardwareInfo> ReadHardwareAsync(LauncherContext context, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
            return new(null, null, "This kit targets Windows.", []);

        string? cpu;
        try
        {
            using var processor = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            cpu = (processor?.GetValue("ProcessorNameString") as string)?.Trim();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            cpu = null;
        }

        var memory = WindowsMemoryHeadroom.Read();
        var memoryLabel = memory is { } ram ? $"{ram.FreeMiB / 1024.0:F1} GiB free / {ram.TotalMiB / 1024.0:F1} GiB" : null;
        string driveLabel;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(context.Root)!);
            driveLabel = $"{drive.AvailableFreeSpace / 1073741824.0:F1} GiB free on {drive.Name}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            driveLabel = "Unavailable";
        }

        string[] gpus;
        try
        {
            gpus = await ReadNvidiaAsync(token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            gpus = ["NVIDIA information is unavailable."];
        }
        return new(cpu, memoryLabel, driveLabel, gpus);
    }

    private static async Task<string[]> ReadNvidiaAsync(CancellationToken token)
    {
        var probe = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(probe))
            probe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
        if (!File.Exists(probe))
            return [];
        var info = new ProcessStartInfo(probe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        info.ArgumentList.Add("--query-gpu=name,memory.free,memory.total");
        info.ArgumentList.Add("--format=csv,noheader");
        using var process = Process.Start(info);
        if (process is null) return [];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(timeout.Token)).WaitAsync(timeout.Token);
            return process.ExitCode == 0
                ? (await stdout).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                : ["NVIDIA information is unavailable."];
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return ["The NVIDIA query timed out."];
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
        }
    }

    private static LogPreview ReadRecentLog(LauncherContext context)
    {
        const int tailBytes = 64 * 1024;
        const int maxLines = 240;
        try
        {
            var folder = new DirectoryInfo(Path.Combine(context.Root, "logs"));
            var latest = folder.Exists
                ? folder.EnumerateFiles("server-*.log").OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault()
                : null;
            if (latest is null)
                return new(null, [], false);

            using var stream = new FileStream(latest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var offset = Math.Max(0, stream.Length - tailBytes);
            stream.Seek(offset, SeekOrigin.Begin);
            // Snapshot only the bounded tail. A running server can continue writing to the file.
            var buffer = new byte[tailBytes];
            var size = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            var start = offset == 0 && buffer.AsSpan(0, size).StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
            using var reader = new StringReader(Encoding.UTF8.GetString(buffer, start, size - start));
            if (offset > 0) reader.ReadLine();
            var tail = new Queue<string>(maxLines);
            var truncated = offset > 0;
            while (reader.ReadLine() is { } line)
            {
                if (tail.Count == maxLines)
                {
                    tail.Dequeue();
                    truncated = true;
                }
                tail.Enqueue(line);
            }
            return new(latest.Name, tail.ToArray(), truncated);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new("Recent server log", [error.Message], false);
        }
    }

}
