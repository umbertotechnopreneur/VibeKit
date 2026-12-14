using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Spectre.Console;

namespace PortableLocalChat;

internal static class LocalPages
{
    private enum Setting { Backend, Port, Context, Alias, GpuLayers, Cache, Documents, Save, Back }

    public static void Settings(LauncherContext context, CancellationToken token)
    {
        var settings = context.LoadSettings();
        string? error = null;
        while (!token.IsCancellationRequested)
        {
            TerminalUi.Begin("Settings", "Applies the next time the server starts.");
            if (error is not null)
                TerminalUi.Notice(error, error: true);
            error = null;
            var choice = TerminalUi.Choose(Enum.GetValues<Setting>(), field => field switch
            {
                Setting.Backend => $"Backend       {settings.RuntimeBackend.ToUpperInvariant()}",
                Setting.Port => $"Port          {settings.Port}",
                Setting.Context => $"Context       {settings.ContextSize:N0} tokens",
                Setting.Alias => $"API model     {settings.ModelAlias}",
                Setting.GpuLayers => $"GPU layers    {settings.GpuLayers}",
                Setting.Cache => $"KV cache      {settings.CacheType}",
                Setting.Documents => $"Documents     {(settings.DocumentsFolder.Length == 0 ? "Off" : settings.DocumentsFolder)}",
                Setting.Save => "Save changes",
                _ => "Back"
            }, Setting.Back);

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
                        settings.Port = AnsiConsole.Prompt(new TextPrompt<int>("Port").DefaultValue(settings.Port));
                        break;
                    case Setting.Context:
                        settings.ContextSize = AnsiConsole.Prompt(new TextPrompt<int>("Context tokens").DefaultValue(settings.ContextSize));
                        break;
                    case Setting.Backend:
                        settings.RuntimeBackend = TerminalUi.Choose(["cpu", "cuda"], value => value.ToUpperInvariant(), settings.RuntimeBackend);
                        break;
                    case Setting.Cache:
                        settings.CacheType = TerminalUi.Choose(["f16", "q8_0", "q4_0"], value => value, settings.CacheType);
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
                }
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                error = failure.Message;
            }
        }
        token.ThrowIfCancellationRequested();
    }

    public static void Api(PortableSettings settings, ServerStatus status, bool interactive)
    {
        var url = $"http://127.0.0.1:{(status.Running ? status.Port : settings.Port)}/v1";
        var model = status.Running && !string.IsNullOrEmpty(status.ModelAlias) ? status.ModelAlias : settings.ModelAlias;
        if (!interactive)
        {
            Console.WriteLine($"Base URL: {url}{Environment.NewLine}Model: {model}{Environment.NewLine}API key: local");
            return;
        }

        string? notice = null;
        while (true)
        {
            TerminalUi.Begin("API", "OpenAI-compatible local endpoint");
            TerminalUi.Detail("Base URL", url);
            TerminalUi.Detail("Model", model);
            TerminalUi.Detail("API key", "local (placeholder)");
            if (notice is not null)
                TerminalUi.Notice(notice);
            var choice = TerminalUi.Choose(["Copy base URL", "Copy model name", "Back"], label => label, "Back");
            if (choice == "Back")
                return;
            Copy(choice == "Copy base URL" ? url : model);
            notice = "Copied.";
        }
    }

    public static async Task DiagnosticsAsync(LauncherContext context, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TerminalUi.Begin("Diagnostics");
            var choice = TerminalUi.Choose(["Hardware", "Recent server log", "Back"], item => item, "Back");
            if (choice == "Back") return;
            if (choice == "Hardware")
                await HardwareAsync(context, token);
            else
                Logs(context);
            _ = TerminalUi.Choose(["Back"], item => item, "Back");
        }
        token.ThrowIfCancellationRequested();
    }

    private static string Enter(string label, string current) =>
        AnsiConsole.Prompt(new TextPrompt<string>(label).DefaultValue(TerminalUi.Escape(current))).Trim();

    private static void EditDocuments(LauncherContext context, PortableSettings settings)
    {
        TerminalUi.Begin("Document folder", "The local document tools can read TXT, Markdown and DOCX here and save new copies.");
        var choice = TerminalUi.Choose(["Choose folder", "Disable document tools", "Back"], label => label, "Back");
        if (choice == "Disable document tools")
            settings.DocumentsFolder = "";
        else if (choice == "Choose folder")
        {
            var path = AnsiConsole.Prompt(new TextPrompt<string>("Folder path (Enter to cancel)").AllowEmpty()).Trim().Trim('"');
            if (path.Length > 0)
                settings.DocumentsFolder = context.ToKitPath(context.ValidateDocumentsFolder(path));
        }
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

    private static async Task HardwareAsync(LauncherContext context, CancellationToken token)
    {
        TerminalUi.Begin("Hardware");
        if (!OperatingSystem.IsWindows())
        {
            TerminalUi.Notice("This kit targets Windows.");
            return;
        }
        using (var processor = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            TerminalUi.Detail("CPU", (processor?.GetValue("ProcessorNameString") as string)?.Trim());
        var memory = new MemoryInfo { Length = (uint)Marshal.SizeOf<MemoryInfo>() };
        if (GlobalMemoryStatusEx(ref memory))
            TerminalUi.Detail("RAM", $"{memory.Available / 1073741824.0:F1} GiB free / {memory.Total / 1073741824.0:F1} GiB");
        var drive = new DriveInfo(Path.GetPathRoot(context.Root)!);
        TerminalUi.Detail("Kit drive", $"{drive.AvailableFreeSpace / 1073741824.0:F1} GiB free on {drive.Name}");
        var probe = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(probe))
            probe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
        if (!File.Exists(probe))
            return;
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
        if (process is null) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var lines = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            foreach (var line in lines.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                TerminalUi.Detail("NVIDIA", line);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            TerminalUi.Notice("The NVIDIA query timed out.");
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

    private static void Logs(LauncherContext context)
    {
        TerminalUi.Begin("Recent server log");
        var folder = new DirectoryInfo(Path.Combine(context.Root, "logs"));
        var latest = folder.Exists
            ? folder.EnumerateFiles("server-*.log").OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault()
            : null;
        if (latest is null)
        {
            TerminalUi.Notice("There are no server logs yet.");
            return;
        }
        TerminalUi.Detail("File", latest.Name);
        using var stream = new FileStream(latest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var offset = Math.Max(0, stream.Length - 16384);
        stream.Seek(offset, SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        if (offset > 0) reader.ReadLine();
        var capacity = Math.Clamp(AnsiConsole.Profile.Height - 11, 4, 18);
        var width = Math.Clamp(AnsiConsole.Profile.Width - 2, 30, 200);
        var tail = new Queue<string>(capacity);
        while (reader.ReadLine() is { } line)
        {
            if (tail.Count == capacity) tail.Dequeue();
            tail.Enqueue(line.Length <= width ? line : line[..(width - 1)] + "…");
        }
        foreach (var line in tail)
            AnsiConsole.MarkupLine($"[grey]{TerminalUi.Escape(line)}[/]");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryInfo
    {
        public uint Length, Load;
        public ulong Total, Available, PageFileTotal, PageFileAvailable, VirtualTotal, VirtualAvailable, ExtendedAvailable;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryInfo memory);
}
