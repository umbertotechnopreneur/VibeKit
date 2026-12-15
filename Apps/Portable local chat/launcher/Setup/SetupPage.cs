using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace PortableLocalChat;

internal static class SetupPage
{
    private const string CudaTerms = "https://docs.nvidia.com/cuda/eula/index.html";
    private enum SetupAction { Images, Install, Inspect, RuntimeTerms, Export, Back }
    private enum CreativeAction { Model, File, Activate, Download, Terms, RuntimeTerms, Disable, Back }

    private sealed record Feedback(string Message, bool Error = false);
    private sealed record ComponentStatus(KitComponent Component, string Status);
    private sealed record SetupChoice(SetupAction Action, string Label, string Description, KitComponent? Component = null);
    private sealed record CreativeRow(CreativeAction Action, int FileIndex = -1);
    private sealed record CreativeSelection(CreativeRow Row, int ModelIndex, CreativeDownloadPlan? Download = null);

    private static readonly SetupChoice Back = new(SetupAction.Back, "↩ Back", "Return to the overview.");

    public static async Task ShowAsync(LauncherContext context, CancellationToken cancellationToken)
    {
        Feedback? feedback = null;
        string? focusedLabel = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TerminalUi.Begin("Setup");
            var runtimes = GetComponentStatus(context.Root, runtimes: true);
            var documentTools = GetComponentStatus(context.Root, runtimes: false);
            TerminalUi.Detail("Chat runtimes", ComponentSummary(runtimes));
            TerminalUi.Detail("Document tools", ComponentSummary(documentTools));
            ShowFeedback(feedback);
            feedback = null;
            AnsiConsole.WriteLine();

            SetupChoice[] choices =
            [
                new(SetupAction.Images, "🎨 Creative models", "Choose and manage Stable Diffusion XL, FLUX or Ideogram."),
                .. runtimes.Concat(documentTools).Where(item => item.Status != "Present").Select(ComponentAction),
                .. runtimes.Where(item => item.Component.Id == "cuda" && item.Status == "Missing")
                    .Select(_ => new SetupChoice(SetupAction.RuntimeTerms, "Open NVIDIA runtime terms",
                        "Review the CUDA license in your browser before installing the NVIDIA runtime.")),
                new(SetupAction.Export, "📦 Export portable kit", "Create a clean portable kit in a new folder."),
                Back
            ];
            var initial = choices.FirstOrDefault(option => option.Label == focusedLabel);
            var choice = TerminalUi.Choose(choices, option => option.Label, Back, option => option.Description,
                initial: initial, selectedSidebar: (option, width, height) => SetupDetails(context, option, width, height),
                keepBody: true);
            focusedLabel = choice.Label;
            try
            {
                switch (choice.Action)
                {
                    case SetupAction.Images:
                        await ShowImagesAsync(context, cancellationToken);
                        break;
                    case SetupAction.Install:
                        if (choice.Component is { } selected)
                            feedback = await InstallComponentAsync(context, selected, cancellationToken);
                        break;
                    case SetupAction.Inspect:
                        if (choice.Component is { } incomplete)
                            feedback = new Feedback($"Move the incomplete package at {incomplete.Destination} before reinstalling.", true);
                        break;
                    case SetupAction.RuntimeTerms:
                        OpenTarget(CudaTerms);
                        break;
                    case SetupAction.Export:
                        feedback = Export(context, cancellationToken);
                        break;
                    default:
                        return;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                feedback = new Feedback(error.Message, true);
            }
        }
    }

    public static async Task ShowImagesAsync(LauncherContext context, CancellationToken cancellationToken)
    {
        var ids = SetupInventory.CreativeModelIds.ToArray();
        var modelIndex = Array.IndexOf(ids, context.LoadSettings().CreativeModel);
        modelIndex = Math.Max(0, modelIndex);
        var focused = new CreativeRow(CreativeAction.Model);
        Feedback? feedback = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var settings = context.LoadSettings();
            var models = ids.Select(id => SetupInventory.GetCreativeModel(context.Root, settings.RuntimeBackend, id)).ToArray();
            TerminalUi.Begin("Creative models", settings.RuntimeBackend.ToUpperInvariant());
            TerminalUi.Detail("Next chat start", settings.CreativeEnabled
                ? SetupInventory.CreativeModelName(settings.CreativeModel)
                : "Image service disabled");
            ShowFeedback(feedback);
            feedback = null;
            var selection = await ReadCreativeSelectionAsync(
                context, settings, models, modelIndex, focused, cancellationToken);
            if (selection.Row.Action == CreativeAction.Back)
                return;

            modelIndex = selection.ModelIndex;
            focused = selection.Row;
            var files = models[modelIndex];
            try
            {
                switch (selection.Row.Action)
                {
                    case CreativeAction.Activate:
                        settings.CreativeModel = files.Id;
                        settings.CreativeEnabled = true;
                        context.SaveSettings(settings);
                        feedback = new Feedback($"{files.Name} will be used the next time chat starts.");
                        break;
                    case CreativeAction.Download when selection.Download is { } plan:
                        TerminalUi.Detail("Downloading", $"{files.Name}  ·  {FormatSize(plan.Bytes)}");
                        await AnsiConsole.Status().StartAsync(TerminalUi.ProgressLabel("Preparing download"), status =>
                            CreativeModelDownload.InstallAsync(plan,
                                message => status.Status(TerminalUi.ProgressLabel(message)), cancellationToken));
                        feedback = new Feedback("Download complete. Choose Use this model on next start to enable it.");
                        focused = new CreativeRow(CreativeAction.Activate);
                        break;
                    case CreativeAction.Terms:
                        OpenTarget(CreativeModelDownload.TermsFor(files));
                        break;
                    case CreativeAction.RuntimeTerms:
                        OpenTarget(CudaTerms);
                        break;
                    case CreativeAction.Disable:
                        feedback = DisableCreative(context, settings, cancellationToken);
                        break;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                feedback = new Feedback(error.Message, true);
            }
        }
    }

    private static Task<CreativeSelection> ReadCreativeSelectionAsync(
        LauncherContext context, PortableSettings settings, CreativeModelFiles[] models, int modelIndex,
        CreativeRow focused, CancellationToken cancellationToken)
    {
        var top = TerminalUi.CurrentRow();
        return TerminalUi.RunInteractionAsync(top, ReadAsync);

        async Task<CreativeSelection> ReadAsync()
        {
            var model = models[modelIndex];
            var files = model.Required.ToArray();
            var choices = CreativeRows(model, files, settings);
            var plan = CreativeModelDownload.Plan(context.Root, settings.RuntimeBackend, model);
            var selected = Math.Max(0, Array.IndexOf(choices, focused));
            var showFullPath = false;
            var confirming = false;
            string? feedback = null;
            var status = string.Join("  ·  ", models.Select(item =>
                $"{ModelShortName(item)} {(item.IsPresent ? "ready" : item.Problem is null ? "missing files" : "check files")}"));

            void Render()
            {
                var choice = choices[selected];
                var file = choice.Action == CreativeAction.File ? files[choice.FileIndex] : null;
                var keys = new List<string>
                {
                    TerminalUi.Key("↑ ↓", "Move"),
                    TerminalUi.Key("Enter", file is null ? "Select" : showFullPath ? "Short" : "Full"),
                    TerminalUi.Key("Esc", "Back")
                };
                if (file is not null)
                {
                    keys.Add(TerminalUi.Key("C", "Copy"));
                    if (ParentExists(file.Path)) keys.Add(TerminalUi.Key("O", "Folder"));
                }
                keys.Add(TerminalUi.Key("← →", "Model"));

                var available = Math.Max(1, TerminalUi.ContentRowsFrom(top) - 1);
                var width = TerminalUi.ContentWidth;
                var lines = new List<IRenderable>();
                if (!confirming && available >= 9)
                    lines.Add(new Text(TerminalUi.Clip(status, width), Style.Parse(TerminalUi.Muted)));
                var path = file is null || confirming ? null :
                    showFullPath ? file.Path : context.ToKitPath(file.Path);
                var details = confirming ? DownloadDetails(model, settings, plan) : Array.Empty<string>();
                var detailRows = Math.Min(details.Length, Math.Max(0, available - lines.Count - 1));
                var pathRows = path is null || available < 5 ? 0 : showFullPath ? Math.Min(3, available / 4) : 1;
                var pageSize = Math.Max(1, available - lines.Count - detailRows - pathRows);
                var first = Math.Clamp(selected - pageSize / 2, 0, Math.Max(0, choices.Length - pageSize));

                for (var index = first; index < Math.Min(choices.Length, first + pageSize); index++)
                {
                    var current = index == selected;
                    var label = CreativeLabel(choices[index], model, modelIndex, models.Length, files, plan, settings);
                    var style = current ? $"bold {TerminalUi.Background} on {TerminalUi.Accent}" : TerminalUi.Primary;
                    lines.Add(new Text(TerminalUi.Clip((current ? "› " : "  ") + label, width), Style.Parse(style)));
                }
                if (pathRows > 0 && path is not null)
                {
                    var label = showFullPath ? "Full path  " : "Path  ";
                    var maxWidth = width > 2 ? width - 1 : width;
                    var pathText = "  " + label + path;
                    lines.Add(new Text(TerminalUi.Clip(pathText, maxWidth * pathRows),
                        Style.Parse(TerminalUi.Muted)) { Overflow = Overflow.Fold });
                }
                foreach (var line in details.Take(detailRows))
                    lines.Add(new Text(TerminalUi.Clip(line, width), Style.Parse(TerminalUi.Muted)));
                var detail = feedback ?? CreativeDescription(choice, model, file, showFullPath);
                if (choices.Length > pageSize)
                    detail = $"{first + 1}–{Math.Min(choices.Length, first + pageSize)} of {choices.Length} · {detail}";
                TerminalUi.DrawInteraction(top, new Rows(lines), string.Join("   ", keys), detail);
            }

            void ChangeModel(int next)
            {
                var prior = choices[selected];
                modelIndex = (next + models.Length) % models.Length;
                model = models[modelIndex];
                files = model.Required.ToArray();
                plan = CreativeModelDownload.Plan(context.Root, settings.RuntimeBackend, model);
                choices = CreativeRows(model, files, settings);
                selected = Math.Max(0, Array.IndexOf(choices, prior));
            }

            Render();
            while (true)
            {
                var key = await TerminalUi.ReadKeyAsync(Render, cancellationToken);
                if (key is null || key.Value.Key == ConsoleKey.Escape)
                    return new CreativeSelection(new CreativeRow(CreativeAction.Back), modelIndex);

                var choice = choices[selected];
                var file = choice.Action == CreativeAction.File ? files[choice.FileIndex] : null;
                if (!(key.Value.Modifiers == 0 && file is not null && key.Value.Key is ConsoleKey.C or ConsoleKey.O))
                    feedback = null;
                switch (key.Value.Key)
                {
                    case ConsoleKey.UpArrow:
                    case ConsoleKey.DownArrow:
                    case ConsoleKey.Home:
                    case ConsoleKey.End:
                        selected = key.Value.Key switch
                        {
                            ConsoleKey.UpArrow => Math.Max(0, selected - 1),
                            ConsoleKey.DownArrow => Math.Min(choices.Length - 1, selected + 1),
                            ConsoleKey.Home => 0,
                            _ => choices.Length - 1
                        };
                        showFullPath = false;
                        break;
                    case ConsoleKey.LeftArrow:
                    case ConsoleKey.RightArrow:
                        ChangeModel(modelIndex + (key.Value.Key == ConsoleKey.LeftArrow ? -1 : 1));
                        showFullPath = false;
                        break;
                    case ConsoleKey.Enter when choice.Action == CreativeAction.Model:
                        ChangeModel(modelIndex + 1);
                        showFullPath = false;
                        break;
                    case ConsoleKey.Enter when file is not null:
                        showFullPath = !showFullPath;
                        break;
                    case ConsoleKey.Enter when choice.Action == CreativeAction.Download:
                        confirming = true;
                        Render();
                        var consent = NeedsCudaTerms(model, settings)
                            ? $"Accept model and NVIDIA terms? Download {FormatSize(plan.Bytes)}."
                            : $"Accept the model terms? Download {FormatSize(plan.Bytes)}.";
                        if (TerminalUi.ConfirmInline(consent))
                            return new CreativeSelection(choice, modelIndex, plan);
                        confirming = false;
                        break;
                    case ConsoleKey.Enter:
                        return new CreativeSelection(choice, modelIndex);
                    case ConsoleKey.C when key.Value.Modifiers == 0 && file is not null:
                        feedback = TryFileAction(() => LocalPages.Copy(file.Path), "Full path copied.");
                        break;
                    case ConsoleKey.O when key.Value.Modifiers == 0 && file is not null:
                        feedback = ParentExists(file.Path)
                            ? TryFileAction(() => OpenTarget(Path.GetDirectoryName(file.Path)!), "Folder opened in File Explorer.")
                            : "The destination folder does not exist yet.";
                        break;
                    default:
                        continue;
                }
                Render();
            }
        }
    }

    private static CreativeRow[] CreativeRows(CreativeModelFiles model, SetupFile[] files, PortableSettings settings)
    {
        var rows = new List<CreativeRow> { new(CreativeAction.Model) };
        for (var index = 0; index < files.Length; index++)
            rows.Add(new CreativeRow(CreativeAction.File, index));
        if (model.IsPresent && (!settings.CreativeEnabled || settings.CreativeModel != model.Id))
            rows.Add(new CreativeRow(CreativeAction.Activate));
        else if (!model.IsPresent && model.Problem is null)
            rows.Add(new CreativeRow(CreativeAction.Download));
        rows.Add(new CreativeRow(CreativeAction.Terms));
        if (NeedsCudaTerms(model, settings)) rows.Add(new CreativeRow(CreativeAction.RuntimeTerms));
        if (settings.CreativeEnabled) rows.Add(new CreativeRow(CreativeAction.Disable));
        rows.Add(new CreativeRow(CreativeAction.Back));
        return rows.ToArray();
    }

    private static string CreativeLabel(CreativeRow row, CreativeModelFiles model, int index, int count,
        SetupFile[] files, CreativeDownloadPlan plan, PortableSettings settings) => row.Action switch
    {
        CreativeAction.Model => $"Model  ‹ {model.Name} ›  ·  {index + 1}/{count}" +
            (settings.CreativeEnabled && settings.CreativeModel == model.Id ? "  ·  Selected" : ""),
        CreativeAction.File => $"  {(files[row.FileIndex].Present ? "● Ready" : "○ Missing"),-10}  {files[row.FileIndex].Label}",
        CreativeAction.Activate => "Use this model on next start",
        CreativeAction.Download => $"Download missing files  ·  {FormatSize(plan.Bytes)}",
        CreativeAction.Terms => "Open model and license",
        CreativeAction.RuntimeTerms => "Open NVIDIA runtime terms",
        CreativeAction.Disable => "Disable creative images",
        _ => "Back"
    };

    private static string CreativeDescription(CreativeRow row, CreativeModelFiles model, SetupFile? file, bool fullPath) =>
        row.Action switch
        {
            CreativeAction.Model => model.Problem ?? "Use ← or → to browse creative models.",
            CreativeAction.File when file is not null => fullPath
                ? "C copies the entire path, including any text beyond the visible area."
                : "Enter shows the full path. C copies it. O opens the folder when available.",
            CreativeAction.Activate => "Select this model for the next chat session.",
            CreativeAction.Download => "Review the terms and verify the download before starting.",
            CreativeAction.Terms => "Open the model page and license in your browser.",
            CreativeAction.RuntimeTerms => "Open the license for the required NVIDIA CUDA files.",
            CreativeAction.Disable => "Stop the image worker and disable it for the next chat session.",
            _ => "Return to the previous screen."
        };

    private static string[] DownloadDetails(CreativeModelFiles model, PortableSettings settings, CreativeDownloadPlan plan)
    {
        var sources = string.Join(", ", plan.Assets.Select(asset => new Uri(asset.Url).Host).Distinct());
        return
        [
            "Files are checked with SHA-256 and Microsoft Defender.",
            $"Download {FormatSize(plan.Bytes)} from {sources}",
            $"Model terms  {CreativeModelDownload.TermsFor(model)}",
            .. (NeedsCudaTerms(model, settings) ? new[] { $"NVIDIA runtime terms  {CudaTerms}" } : Array.Empty<string>())
        ];
    }

    private static bool NeedsCudaTerms(CreativeModelFiles files, PortableSettings settings) =>
        SetupInventory.IsCuda(settings.RuntimeBackend) && !files.Executable.Present;

    private static string ModelShortName(CreativeModelFiles files) => files.Id switch
    {
        "sdxl" => "SDXL",
        "flux" => "FLUX",
        "ideogram" => "Ideogram",
        _ => files.Name
    };

    private static Feedback DisableCreative(LauncherContext context, PortableSettings settings, CancellationToken cancellationToken)
    {
        settings.CreativeEnabled = false;
        context.SaveSettings(settings);
        try
        {
            new ServerCompanions(context).StopCreative(cancellationToken);
            return new Feedback("Creative images disabled.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new Feedback($"Creative images are disabled for the next start. {error.Message}", true);
        }
    }

    private static bool ParentExists(string path) => Directory.Exists(Path.GetDirectoryName(path));

    private static string TryFileAction(Action action, string success)
    {
        try
        {
            action();
            return success;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception)
        {
            return error.Message;
        }
    }

    private static ComponentStatus[] GetComponentStatus(string root, bool runtimes) =>
        KitComponentCatalog.List(root, runtimes)
            .Select(component => new ComponentStatus(component,
                SetupInventory.DescribeFiles(component.Destination, component.Required)))
            .ToArray();

    private static string ComponentSummary(IEnumerable<ComponentStatus> components) =>
        string.Join(" · ", components.Select(item => $"{ShortComponentName(item.Component)} {item.Status.ToLowerInvariant()}"));

    private static string ShortComponentName(KitComponent component) => component.Id switch
    {
        "cpu" => "CPU",
        "cuda" => "CUDA",
        "ocr" => "OCR",
        "repair" => "LaMa repair",
        _ => component.Name
    };

    private static SetupChoice ComponentAction(ComponentStatus item)
    {
        var component = item.Component;
        if (item.Status == "Incomplete")
            return new SetupChoice(SetupAction.Inspect, $"{component.Name} · incomplete",
                "Show which folder needs attention before reinstalling.", component);
        return new SetupChoice(SetupAction.Install, $"Install {component.Name}",
            $"Review the {FormatSize(component.Assets.Sum(asset => asset.Bytes))} download and confirm installation.", component);
    }

    private static IRenderable SetupDetails(LauncherContext context, SetupChoice choice, int width, int height)
    {
        string[] lines = choice switch
        {
            { Action: SetupAction.Install, Component: { } component } =>
            [
                $"Download  {FormatSize(component.Assets.Sum(asset => asset.Bytes))}",
                $"Destination  {context.ToKitPath(component.Destination)}",
                "Verified with SHA-256 and Microsoft Defender.",
                .. (component.Id == "cuda" ? new[] { $"NVIDIA terms  {CudaTerms}" } : Array.Empty<string>())
            ],
            { Action: SetupAction.Inspect, Component: { } component } =>
                [$"Move the incomplete component at {context.ToKitPath(component.Destination)} before reinstalling."],
            { Action: SetupAction.Export } =>
                ["Launcher, web UI, Visual C++ libraries and licenses", "Requires .NET 10 Runtime for Windows x64."],
            _ => [choice.Description]
        };
        return new Rows(lines.Take(height).Select(line =>
            new Text(TerminalUi.Clip(line, width), Style.Parse(TerminalUi.Muted))));
    }

    private static async Task<Feedback?> InstallComponentAsync(
        LauncherContext context, KitComponent component, CancellationToken cancellationToken)
    {
        var size = FormatSize(component.Assets.Sum(asset => asset.Bytes));
        var consent = component.Id == "cuda"
            ? $"Accept NVIDIA terms and install ({size}) with a Defender scan?"
            : $"Install {component.Name} ({size}) with a Microsoft Defender scan?";
        if (!TerminalUi.ConfirmInline(consent))
            return null;
        ClearSetupActions();
        TerminalUi.Detail("Installing", component.Name);
        TerminalUi.Detail("Destination", context.ToKitPath(component.Destination));
        await AnsiConsole.Status().StartAsync(TerminalUi.ProgressLabel("Preparing download"), status =>
            KitComponentCatalog.InstallAsync(context.Root, component,
                message => status.Status(TerminalUi.ProgressLabel(message)), cancellationToken));
        return new Feedback($"{component.Name} is ready.");
    }

    private static Feedback? Export(LauncherContext context, CancellationToken cancellationToken)
    {
        ClearSetupActions();
        TerminalUi.Detail("Export", "Clean kit with launcher, web UI and licenses");
        TerminalUi.Detail("Prerequisite", ".NET 10 Runtime for Windows x64 on the destination PC");
        var destination = AnsiConsole.Prompt(new TextPrompt<string>(
                TerminalUi.PromptLabel("New destination folder (Enter to go back)"))
            .AllowEmpty()).Trim().Trim('"');
        if (destination.Length == 0)
            return null;

        var path = PortableKitExport.Create(context, destination, cancellationToken);
        return new Feedback($"Portable kit created at {path}");
    }

    private static void ClearSetupActions() =>
        TerminalUi.DrawInteraction(TerminalUi.CurrentRow(), new Text(string.Empty), TerminalUi.MenuKeys, null);

    private static void OpenTarget(string target)
    {
        using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private static void ShowFeedback(Feedback? feedback)
    {
        if (feedback is not null)
            TerminalUi.Notice(feedback.Message, feedback.Error);
    }

    private static string FormatSize(long bytes) => bytes >= 1_000_000_000
        ? $"{bytes / 1_000_000_000d:0.##} GB"
        : $"{bytes / 1_000_000d:0.#} MB";
}
