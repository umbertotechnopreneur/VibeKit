using Spectre.Console;
using Spectre.Console.Rendering;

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
    private enum StorageAction { OpenFolder, ToggleCleanup, DeleteScope, Back }
    private sealed record Usage(string Name, long Bytes);
    private sealed record Weight(string Anchor, FileInfo File, bool Creative);
    private sealed record Removal(string Label, List<Weight> Files, long Bytes);
    private sealed record StorageChoice(StorageAction Action, Usage? Folder = null, Removal? Scope = null);

    public static async Task ShowAsync(LauncherContext context, ServerRuntime server, CancellationToken token)
    {
        string directory = context.Root;
        string? notice = null;
        bool error = false;
        var cleanup = new StorageChoice(StorageAction.ToggleCleanup);
        var back = new StorageChoice(StorageAction.Back);
        Removal[]? removals = null;
        StorageChoice? nextFocus = null;
        (Usage[] Folders, Usage[] Files)? measured = null;
        while (!token.IsCancellationRequested)
        {
            bool atRoot = directory.Equals(context.Root, StringComparison.OrdinalIgnoreCase);
            TerminalUi.Begin("Storage", directory);
            if (notice is not null)
            {
                TerminalUi.Notice(notice, error);
                notice = null;
                error = false;
            }

            if (measured is null)
            {
                await AnsiConsole.Status().StartAsync(TerminalUi.ProgressLabel("Measuring local files"), async _ =>
                {
                    measured = await Task.Run(() =>
                        (Measure(directory, token), MeasureFiles(directory, token)), token);
                });
            }
            var (folders, files) = measured ?? ([], []);
            if (atRoot)
            {
                var drive = new DriveInfo(Path.GetPathRoot(context.Root)!);
                TerminalUi.Detail("Free on " + drive.Name, Size(drive.AvailableFreeSpace));
            }
            TerminalUi.Detail("Sizes", "Logical file sizes · links skipped");

            var choices = folders.Select(folder => new StorageChoice(StorageAction.OpenFolder, folder));
            if (atRoot)
            {
                choices = choices.Append(cleanup);
                if (removals is not null)
                    choices = choices.Concat(removals.Select(scope => new StorageChoice(StorageAction.DeleteScope, Scope: scope)));
            }
            // Keep the storage rows on display while the footer asks for consent.
            var scopesVisible = removals is not null;
            var selected = TerminalUi.Choose(choices.Append(back), item => item.Action switch
            {
                StorageAction.OpenFolder => $"{Size(item.Folder!.Bytes),10}  {item.Folder.Name}",
                StorageAction.ToggleCleanup => scopesVisible ? "Hide model cleanup" : "Delete model weights",
                StorageAction.DeleteScope => $"    {item.Scope!.Label}   {Size(item.Scope.Bytes)}",
                _ => "Back"
            }, scopesVisible ? cleanup : back, item => item.Action switch
            {
                StorageAction.OpenFolder => "Open folder",
                StorageAction.ToggleCleanup => scopesVisible ? "Return to the folder list." : "Review the weights that can be removed.",
                StorageAction.DeleteScope => $"{item.Scope!.Files.Count} files. The server must be stopped before deletion.",
                _ => atRoot ? "Return to Overview" : "Open the parent folder"
            }, sidebar: files.Length == 0 ? null : width => FilePreview(files, width), initial: nextFocus, keepBody: true);

            nextFocus = null;
            if (selected.Action == StorageAction.Back)
            {
                if (atRoot) return;
                directory = Path.GetDirectoryName(directory)!;
                measured = null;
            }
            else if (selected.Folder is { } folder)
            {
                var target = Path.GetFullPath(Path.Combine(directory, folder.Name));
                RequireOrdinaryPath(context.Root, target);
                removals = null;
                directory = target;
                measured = null;
            }
            else
            {
                try
                {
                    await ApplyCleanupChoiceAsync(selected);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    notice = failure.Message;
                    error = true;
                }
            }
        }
        token.ThrowIfCancellationRequested();

        async Task ApplyCleanupChoiceAsync(StorageChoice selected)
        {
            if (selected.Action == StorageAction.ToggleCleanup)
            {
                nextFocus = cleanup;
                if (removals is not null)
                {
                    removals = null;
                    return;
                }
                removals = DeletionOptions(context, token);
                if (removals.Length == 0)
                {
                    removals = null;
                    notice = "No model weights are stored in this kit.";
                }
                else
                    nextFocus = new StorageChoice(StorageAction.DeleteScope, Scope: removals[0]);
                return;
            }

            var scope = selected.Scope!;
            nextFocus = selected;
            if (!TerminalUi.ConfirmInline($"Permanently delete {scope.Files.Count} files ({Size(scope.Bytes)})?"))
                return;
            try
            {
                notice = await server.WhileStoppedAsync(() => Delete(context, scope.Files, token), token);
            }
            finally
            {
                measured = null;
                removals = null;
                nextFocus = cleanup;
            }
        }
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

    private static Removal[] DeletionOptions(LauncherContext context, CancellationToken token)
    {
        var all = Plan(context, "all", token);
        if (all.Count == 0)
            return [];
        var scopes = new[]
        {
            (Label: "Chat models and projectors", Files: all.FindAll(file => !file.Creative)),
            (Label: "Creative models and encoders", Files: all.FindAll(file => file.Creative)),
            (Label: "All model weights", Files: all)
        };
        return scopes.Where(item => item.Files.Count > 0)
            .Select(item => new Removal(item.Label, item.Files, item.Files.Sum(file => file.File.Length))).ToArray();
    }

    private static Usage[] MeasureFiles(string path, CancellationToken token)
    {
        var files = new List<Usage>();
        foreach (var file in new DirectoryInfo(path).EnumerateFiles())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    files.Add(new Usage(file.Name, file.Length));
            }
            catch (FileNotFoundException) { }
        }
        return files.OrderByDescending(file => file.Bytes).ToArray();
    }

    private static IRenderable FilePreview(Usage[] files, int width)
    {
        var shown = Math.Min(files.Length, width < 40 || TerminalUi.ContentWidth < 72 ? 4 :
            Math.Clamp(TerminalUi.ContentRowsFrom(TerminalUi.CurrentRow()) - 3, 2, 12));
        var rows = new List<IRenderable>
        {
            new Markup($"[bold {TerminalUi.Primary}]Files in this folder[/]"),
        };
        rows.AddRange(files.Take(shown).Select(file => new Text(
            $"{Size(file.Bytes),12}   {TerminalUi.Plain(file.Name)}", Style.Parse(TerminalUi.Primary))
            { Overflow = Overflow.Ellipsis }));
        if (shown < files.Length)
            rows.Add(new Markup($"[{TerminalUi.Muted}]{shown} largest of {files.Length} files[/]"));
        return new Rows(rows);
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
