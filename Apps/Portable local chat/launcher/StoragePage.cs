using Spectre.Console;

namespace PortableLocalChat;

internal static class StoragePage
{
    private static readonly EnumerationOptions NoLinks = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
        RecurseSubdirectories = true
    };

    private static readonly string[] WeightSuffixes = [".gguf", ".safetensors"];
    private sealed record Usage(string Name, long Bytes, bool Directory = true);
    private sealed record Weight(string Anchor, FileInfo File, bool Creative);

    public static async Task ShowAsync(LauncherContext context, ServerRuntime server, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TerminalUi.Begin("Storage", context.Root);
            var choice = TerminalUi.Choose(["Folder sizes", "Delete model weights", "Back"], item => item, "Back");
            if (choice == "Back") return;
            if (choice == "Folder sizes")
                await ShowUsageAsync(context, token);
            else
            {
                TerminalUi.Begin("Delete model weights");
                var scope = TerminalUi.Choose(["chat", "creative", "all", "Back"], item => item switch
                {
                    "chat" => "Chat models and projectors",
                    "creative" => "Creative models and encoders",
                    "all" => "All model weights in this kit",
                    _ => "Back"
                }, "Back");
                if (scope == "Back") continue;
                var plan = Plan(context, scope, token);
                TerminalUi.Notice(Summary(plan, scope));
                if (plan.Count > 0 && TerminalUi.Confirm($"Permanently delete {plan.Count} model files from this kit?"))
                    TerminalUi.Notice(await server.WhileStoppedAsync(() => Delete(context, plan, token), token));
                _ = TerminalUi.Choose(["Back"], item => item, "Back");
            }
        }
        token.ThrowIfCancellationRequested();
    }

    public static async Task PrintUsageAsync(LauncherContext context, CancellationToken token)
    {
        var usage = await Task.Run(() => Measure(context.Root, token), token);
        var drive = new DriveInfo(Path.GetPathRoot(context.Root)!);
        Print(usage, $"Kit drive {drive.Name}    {Size(drive.AvailableFreeSpace)} free", maxRows: int.MaxValue);
    }

    public static async Task NukeAsync(LauncherContext context, ServerRuntime server, string scope, bool confirmed, CancellationToken token)
    {
        var plan = Plan(context, scope, token);
        Console.WriteLine(Summary(plan, scope));
        if (confirmed && plan.Count > 0)
            Console.WriteLine(await server.WhileStoppedAsync(() => Delete(context, plan, token), token));
        else if (plan.Count > 0)
            Console.WriteLine($"Preview only. Run nuke models {scope} --yes to delete these files.");
    }

    private static async Task ShowUsageAsync(LauncherContext context, CancellationToken token)
    {
        var directory = context.Root;
        while (!token.IsCancellationRequested)
        {
            TerminalUi.Begin("Folder sizes", directory);
            Usage[] rows = [];
            await AnsiConsole.Status().StartAsync("Measuring local files", async _ =>
            {
                rows = await Task.Run(() => Measure(directory, token), token);
            });
            TerminalUi.Detail("Sizes", "Logical file sizes · links skipped");
            var back = new Usage("Back", 0, false);
            var files = new Usage("Files in this folder", -1, false);
            var child = TerminalUi.Choose(rows.Append(files).Append(back), item =>
                item.Directory ? $"{Size(item.Bytes),12}   {item.Name}" : item.Name, back);
            if (child == back)
            {
                if (directory.Equals(context.Root, StringComparison.OrdinalIgnoreCase)) return;
                directory = Path.GetDirectoryName(directory)!;
            }
            else if (child == files)
            {
                TerminalUi.Begin("Files in this folder", directory);
                var contents = new DirectoryInfo(directory).EnumerateFiles()
                    .Where(file => !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    .Select(file => new Usage(file.Name, file.Length, false))
                    .OrderByDescending(file => file.Bytes)
                    .ToArray();
                Print(contents, "Largest files", Math.Clamp(AnsiConsole.Profile.Height - 13, 2, 12));
                _ = TerminalUi.Choose(["Back"], item => item, "Back");
            }
            else
            {
                var target = Path.GetFullPath(Path.Combine(directory, child.Name));
                RequireOrdinaryPath(context.Root, target);
                directory = target;
            }
        }
        token.ThrowIfCancellationRequested();
    }

    private static Usage[] Measure(string path, CancellationToken token) =>
        new DirectoryInfo(path).EnumerateDirectories("*", new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true
        })
        .Select(folder =>
        {
            long bytes = 0;
            foreach (var file in folder.EnumerateFiles("*", NoLinks))
            {
                token.ThrowIfCancellationRequested();
                try { bytes += file.Length; }
                catch (FileNotFoundException) { }
            }
            return new Usage(folder.Name, bytes);
        })
        .OrderByDescending(item => item.Bytes)
        .ToArray();

    private static void Print(Usage[] rows, string description, int maxRows)
    {
        var table = new Table().RoundedBorder().BorderColor(Color.Grey)
            .AddColumn("Name").AddColumn(new TableColumn("Size").RightAligned());
        foreach (var row in rows.Take(maxRows))
            table.AddRow(TerminalUi.Escape(row.Name), Size(row.Bytes));
        AnsiConsole.Write(table);
        TerminalUi.Detail(description, rows.Length > maxRows ? $"{maxRows} of {rows.Length} shown" : null);
    }

    private static List<Weight> Plan(LauncherContext context, string scope, CancellationToken token)
    {
        if (scope is not ("chat" or "creative" or "all"))
            throw new ArgumentException("Use chat, creative, or all as the nuke scope.");
        var candidates = new[]
        {
            (Anchor: Path.Combine(context.Root, "models"), Creative: false),
            (Anchor: Path.Combine(context.Root, "runtime", "creative", "models"), Creative: true)
        };
        var plan = new List<Weight>();
        foreach (var (anchor, creative) in candidates)
        {
            if (!Directory.Exists(anchor) || (scope != "all" && creative != (scope == "creative")))
                continue;
            RequireOrdinaryPath(context.Root, anchor);
            foreach (var file in new DirectoryInfo(anchor).EnumerateFiles("*", NoLinks))
            {
                token.ThrowIfCancellationRequested();
                if (WeightSuffixes.Any(suffix => file.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
                    plan.Add(new Weight(anchor, file, creative));
            }
        }
        return plan;
    }

    private static string Delete(LauncherContext context, List<Weight> plan, CancellationToken token)
    {
        using var downloadLock = SetupTransfer.Lock(context.Root);
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var removedCreative = false;
        long bytes = 0;
        try
        {
            foreach (var entry in plan)
            {
                token.ThrowIfCancellationRequested();
                RequireOrdinaryPath(context.Root, entry.Anchor);
                if (!File.Exists(entry.File.FullName))
                    continue;
                RequireOrdinaryPath(entry.Anchor, entry.File.FullName);
                var size = new FileInfo(entry.File.FullName).Length;
                File.Delete(entry.File.FullName);
                bytes += size;
                removed.Add(entry.File.FullName);
                removedCreative |= entry.Creative;
            }
        }
        finally
        {
            if (removed.Count > 0)
                ClearRemovedSelections(context, removed, removedCreative);
        }
        return $"Deleted {removed.Count} model files · {Size(bytes)}.";
    }

    private static void ClearRemovedSelections(LauncherContext context, HashSet<string> removed, bool removedCreative)
    {
        var settings = context.LoadSettings();
        var modelRemoved = settings.SelectedModel.Length > 0 && removed.Contains(context.ResolvePath(settings.SelectedModel));
        var projectorRemoved = settings.SelectedProjector.Length > 0 && removed.Contains(context.ResolvePath(settings.SelectedProjector));
        var disableCreative = settings.CreativeEnabled && (removedCreative ||
            !SetupInventory.GetCreativeModel(context.Root, settings.RuntimeBackend, settings.CreativeModel).IsPresent);
        if (modelRemoved) settings.SelectedModel = "";
        if (modelRemoved || projectorRemoved) settings.SelectedProjector = "";
        if (disableCreative) settings.CreativeEnabled = false;
        if (modelRemoved || projectorRemoved || disableCreative)
            context.SaveSettings(settings);
    }

    private static void RequireOrdinaryPath(string parent, string path)
    {
        var relative = Path.GetRelativePath(parent, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("The path is outside the selected folder.");
        var current = path;
        while (true)
        {
            if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException($"A filesystem link cannot be used here ({current}).");
            if (current.Equals(parent, StringComparison.OrdinalIgnoreCase))
                return;
            current = Path.GetDirectoryName(current) ?? throw new InvalidOperationException("Invalid folder path.");
        }
    }

    private static string Summary(List<Weight> plan, string scope) =>
        $"{scope}: {plan.Count} model files · {Size(plan.Sum(entry => entry.File.Length))}.";

    internal static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / 1073741824.0:F2} GiB"
        : bytes >= 1L << 20 ? $"{bytes / 1048576.0:F1} MiB"
        : bytes >= 1L << 10 ? $"{bytes / 1024.0:F1} KiB" : $"{bytes} B";
}
