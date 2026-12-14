using System.Text.Json;
using System.Text.RegularExpressions;

namespace PortableLocalChat;

internal static class PortableKitExport
{
    private const string DepsFile = "PortableLocalChat.deps.json";
    private static readonly string[] LauncherEntryFiles =
    [
        "PortableLocalChat.exe", "PortableLocalChat.dll", DepsFile, "PortableLocalChat.runtimeconfig.json"
    ];

    private static readonly string[] VisualCppFiles =
    [
        "concrt140.dll", "msvcp140.dll", "msvcp140_1.dll", "msvcp140_2.dll",
        "msvcp140_atomic_wait.dll", "msvcp140_codecvt_ids.dll", "vccorlib140.dll",
        "vcruntime140.dll", "vcruntime140_1.dll", "vcruntime140_threads.dll"
    ];

    private static readonly HashSet<string> WebRootFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "index.html", "build.json", "sw.js", "manifest.webmanifest", "repair-worker.js", "ocr-worker.js"
    };

    private static readonly HashSet<string> WebExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".js", ".mjs", ".html", ".css", ".json", ".webmanifest", ".wasm", ".svg", ".png",
        ".ico", ".webp", ".jpg", ".jpeg", ".woff", ".woff2", ".ttf", ".otf"
    };

    public static string Create(LauncherContext context, string destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination, context.Root));
        var parent = Path.GetDirectoryName(target);
        if (parent is null || !Directory.Exists(parent) || Directory.Exists(target) || File.Exists(target))
            throw new IOException("Choose a new destination folder inside an existing directory.");

        var sourceLauncher = Path.Combine(context.Root, "artifacts", "launcher");
        var sourceWeb = Path.Combine(context.Root, "artifacts", "web-ui");
        var sourceLicenses = Path.Combine(context.Root, "licenses");
        foreach (var source in new[] { sourceLauncher, sourceWeb, sourceLicenses })
        {
            SetupTransfer.AssertOrdinaryPath(source);
            if (target.Equals(source, StringComparison.OrdinalIgnoreCase)
                || target.StartsWith(Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a destination outside the files being exported.");
        }
        var launcherFiles = PublishedLauncherFiles(sourceLauncher);
        foreach (var name in launcherFiles)
        {
            if (!File.Exists(Path.Combine(sourceLauncher, name)))
                throw new FileNotFoundException("Publish the Windows x64 launcher from source before exporting a kit.", name);
        }
        if (!File.Exists(Path.Combine(sourceWeb, "index.html")))
            throw new FileNotFoundException("Build the local web UI from source before exporting a kit.");

        SetupTransfer.AssertOrdinaryPath(parent);
        var stage = Path.Combine(parent, ".chat-kit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var launcherTarget = Path.Combine(stage, "artifacts", "launcher");
            Directory.CreateDirectory(launcherTarget);
            foreach (var name in launcherFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var targetFile = Path.Combine(launcherTarget, name);
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                CopyFile(Path.Combine(sourceLauncher, name), targetFile);
            }

            CopyWeb(sourceWeb, Path.Combine(stage, "artifacts", "web-ui"), cancellationToken);
            if (Directory.Exists(sourceLicenses))
                CopyDirectory(sourceLicenses, Path.Combine(stage, "licenses"), false, cancellationToken);

            var sourceRuntime = Path.Combine(context.Root, "runtime");
            var targetRuntime = Path.Combine(stage, "runtime");
            var targetCpu = Path.Combine(targetRuntime, "cpu");
            Directory.CreateDirectory(targetCpu);
            foreach (var name in VisualCppFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = new[] { Path.Combine(sourceRuntime, name), Path.Combine(sourceRuntime, "cpu", name) }
                    .FirstOrDefault(File.Exists)
                    ?? throw new FileNotFoundException("The kit is missing an app-local Visual C++ runtime file.", name);
                CopyFile(source, Path.Combine(targetRuntime, name));
                CopyFile(source, Path.Combine(targetCpu, name));
            }

            foreach (var folder in new[] { "cache", "downloads", "logs", "models", "temp" })
                Directory.CreateDirectory(Path.Combine(stage, folder));
            var defaults = new PortableSettings { ContextSize = 4096 };
            var settings = JsonSerializer.Serialize(defaults, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                WriteIndented = true
            });
            File.WriteAllText(Path.Combine(stage, "settings.json"), settings);

            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(stage, target);
            return target;
        }
        catch
        {
            try
            {
                SetupTransfer.AssertOrdinaryPath(stage);
                if (Directory.Exists(stage))
                    Directory.Delete(stage, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"The export was interrupted and files remain at {stage}.", error);
            }
            throw;
        }
    }

    private static string[] PublishedLauncherFiles(string directory)
    {
        var path = Path.Combine(directory, DepsFile);
        SetupTransfer.AssertOrdinaryPath(path);
        if (!File.Exists(path))
            throw new FileNotFoundException("Publish the Windows x64 launcher from source before exporting a kit.", path);
        using var file = File.OpenRead(path);
        using var document = JsonDocument.Parse(file);
        var manifest = document.RootElement;
        var name = manifest.GetProperty("runtimeTarget").GetProperty("name").GetString();
        if (name is null || !name.EndsWith("/win-x64", StringComparison.Ordinal) ||
            !manifest.GetProperty("targets").TryGetProperty(name, out var target))
            throw new InvalidDataException("The launcher manifest does not describe a Windows x64 publish.");

        var paths = LauncherEntryFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var library in target.EnumerateObject())
        {
            foreach (var kind in new[] { "runtime", "native", "resources" })
            {
                if (!library.Value.TryGetProperty(kind, out var assets))
                    continue;
                foreach (var asset in assets.EnumerateObject())
                {
                    var nameParts = asset.Name.Split('/');
                    if (nameParts.Any(part => !IsFileComponent(part)))
                        throw new InvalidDataException("The launcher manifest contains an invalid asset path.");

                    var leaf = nameParts[^1];
                    if (leaf == "_._")
                        continue;
                    if (kind != "resources")
                    {
                        paths.Add(leaf);
                        continue;
                    }
                    var locale = asset.Value.GetProperty("locale").GetString();
                    if (locale is null || !IsFileComponent(locale))
                        throw new InvalidDataException("The launcher manifest contains an invalid resource locale.");
                    paths.Add(Path.Combine(locale, leaf));
                }
            }
        }
        return paths.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool IsFileComponent(string name) =>
        name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && !name.EndsWith('.') && !name.EndsWith(' ');

    private static void CopyWeb(string source, string destination, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destination);
        foreach (var item in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, item.Name);
            if (item is DirectoryInfo && item.Name is "_app" or "recommended-mcp")
                CopyDirectory(item.FullName, target, true, cancellationToken);
            else if (item is FileInfo && (WebRootFiles.Contains(item.Name) || Regex.IsMatch(item.Name,
                @"\A(?:workbox-[\w-]+\.js|favicon(?:-dark)?\.(?:ico|svg)|(?:pwa|apple-(?:splash|touch-icon)|maskable-icon)-[\w-]+\.png)\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)))
                CopyFile(item.FullName, target);
        }
    }

    private static void CopyDirectory(string source, string destination, bool web, CancellationToken cancellationToken)
    {
        SetupTransfer.AssertOrdinaryPath(source);
        Directory.CreateDirectory(destination);
        foreach (var item in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
                || item.Name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase))
                continue;
            var target = Path.Combine(destination, item.Name);
            if (item is DirectoryInfo)
                CopyDirectory(item.FullName, target, web, cancellationToken);
            else if (!web || WebExtensions.Contains(item.Extension))
                CopyFile(item.FullName, target);
        }
    }

    private static void CopyFile(string source, string destination)
    {
        SetupTransfer.AssertOrdinaryPath(source);
        File.Copy(source, destination);
    }
}
