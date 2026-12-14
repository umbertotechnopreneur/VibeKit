using System.Diagnostics;

namespace PortableLocalChat;

internal static class WebUiBuild
{
    private static readonly string[] AssetFolders = ["repair", "ocr"];

    public static async Task PublishAsync(LauncherContext context, CancellationToken token)
    {
        var source = Path.Combine(context.Root, "ui-source", "tools", "ui");
        var vite = Path.Combine(source, "node_modules", "vite", "bin", "vite.js");
        if (!File.Exists(vite))
            throw new InvalidOperationException("The UI source and its existing local Vite installation are required.");

        var artifacts = Directory.CreateDirectory(Path.Combine(context.Root, "artifacts"));
        RequireDirectory(artifacts.FullName);
        var live = Path.Combine(artifacts.FullName, "web-ui");
        var staging = Path.Combine(artifacts.FullName, $"web-ui-stage-{Guid.NewGuid():N}");
        var backup = Path.Combine(artifacts.FullName, $"web-ui-old-{Guid.NewGuid():N}");
        try
        {
            await BuildAsync(source, vite, staging, token);
            foreach (var file in new[] { "index.html", "repair-worker.js", "ocr-worker.js" })
            {
                if (!File.Exists(Path.Combine(staging, file)))
                    throw new InvalidOperationException($"Vite did not produce {file}.");
            }
            RequireDirectory(staging);
            RequireDirectory(Path.Combine(staging, "_app"));
            CheckForLinks(staging);
            if (AssetFolders.Any(name => Directory.Exists(Path.Combine(staging, name))))
                throw new InvalidOperationException("Keep installed OCR and repair resources in the current build only.");

            if (Directory.Exists(live))
            {
                RequireDirectory(live);
                CheckForLinks(live);
                Directory.Move(live, backup);
            }
            try
            {
                foreach (var name in AssetFolders)
                {
                    var installed = Path.Combine(backup, name);
                    if (Directory.Exists(installed))
                        Directory.Move(installed, Path.Combine(staging, name));
                }
                Directory.Move(staging, live);
            }
            catch
            {
                if (Directory.Exists(backup))
                {
                    foreach (var name in AssetFolders)
                    {
                        var moved = Path.Combine(staging, name);
                        if (Directory.Exists(moved))
                            Directory.Move(moved, Path.Combine(backup, name));
                    }
                    Directory.Move(backup, live);
                }
                throw;
            }
            DeleteTemporary(artifacts.FullName, backup, "web-ui-old-");
            Console.WriteLine($"Published the chat interface to {live}");
        }
        finally
        {
            DeleteTemporary(artifacts.FullName, staging, "web-ui-stage-");
        }
    }

    private static async Task BuildAsync(string source, string vite, string staging, CancellationToken token)
    {
        var start = new ProcessStartInfo("node.exe") { WorkingDirectory = source, UseShellExecute = false };
        start.ArgumentList.Add(vite);
        start.ArgumentList.Add("build");
        start.Environment["LLAMA_UI_OUT_DIR"] = staging;
        start.Environment["PORTABLE_CHAT_UI_BUILD"] =
            DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Node.js.");
        try
        {
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
            throw;
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException("The source build failed. The previous UI is still in place.");
    }

    private static void RequireDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Expected an ordinary directory at {path}.");
    }

    private static void CheckForLinks(string path)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(path));
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"Unexpected filesystem link in {folder.FullName}.");
                if (entry is DirectoryInfo child)
                    pending.Push(child);
            }
        }
    }

    private static void DeleteTemporary(string parent, string path, string prefix)
    {
        if (!Directory.Exists(path)) return;
        RequireDirectory(path);
        CheckForLinks(path);
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), parent, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(path).StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileName(path)[prefix.Length..], "N", out _))
            throw new IOException($"Refusing to clean a directory outside the current build: {path}");
        Directory.Delete(path, recursive: true);
    }
}
