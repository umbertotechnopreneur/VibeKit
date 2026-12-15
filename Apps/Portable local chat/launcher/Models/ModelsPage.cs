using Spectre.Console;
using Spectre.Console.Rendering;

namespace PortableLocalChat;

internal static class ModelsPage
{
    private sealed record Choice(string Label, string Value, long Bytes = 0);
    private sealed record PresetChoice(string Label, ModelPreset? Preset);
    private sealed record PageNotice(string Message, bool Error = false);
    private sealed record ProjectorChoice(string Name, string Value, long Bytes);
    private static readonly ProjectorChoice TextOnly = new("Text only", "", 0);
    private static readonly Choice Download = new("Download a chat model", "download");
    private static readonly Choice Back = new("Back", "");
    private static readonly PresetChoice PresetBack = new("Back", null);

    private sealed class ProjectorPicker(ProjectorChoice[] choices, string? error = null)
    {
        private int index;
        internal ProjectorChoice Current => choices[index];
        internal string? Error => error;
        internal bool HasOptions => choices.Length > 1;

        internal bool Adjust(int direction)
        {
            if (!HasOptions) return false;
            index = (index + direction + choices.Length) % choices.Length;
            return true;
        }
    }

    internal static async Task ShowAsync(LauncherContext context, CancellationToken cancellationToken)
    {
        PageNotice? notice = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            TerminalUi.Begin("Models", "The selected chat model and projector apply at the next server start.");
            var settings = context.LoadSettings();
            TerminalUi.Detail("Next model", Path.GetFileName(settings.SelectedModel));
            TerminalUi.Detail("Next projector", Path.GetFileName(settings.SelectedProjector));
            if (notice is not null)
                TerminalUi.Notice(notice.Message, notice.Error);
            Choice[] models = [];
            try
            {
                models = InstalledChoices(context, settings);
                if (models.Length == 0)
                {
                    notice = await DownloadModelAsync(context, cancellationToken, emptyKit: true);
                    if (notice is null) return;
                    continue;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                TerminalUi.Notice(error.Message, error: true);
            }
            var projectors = new Dictionary<Choice, ProjectorPicker>();
            ProjectorPicker? PickerFor(Choice item)
            {
                if (item == Download || item == Back) return null;
                if (!projectors.TryGetValue(item, out var picker))
                {
                    picker = LocalProjectors(context, settings, item.Value);
                    projectors.Add(item, picker);
                }
                return picker;
            }
            var selected = TerminalUi.Choose(models.Append(Download).Append(Back), item => item.Label, Back,
                item => item == Download ? "Browse downloadable chat models." : item == Back
                    ? "Return to the overview." : DescribeProjector(PickerFor(item)!),
                adjust: (item, direction) => PickerFor(item)?.Adjust(direction) == true,
                selectedSidebar: (item, width, height) => PickerFor(item) is { } picker
                    ? ModelDetails(Path.GetFileName(item.Value), item.Bytes, picker, width, height)
                    : new Text(item == Download ? "Browse the model catalog" : "Return to the overview"));
            if (selected == Back)
                return;
            if (selected == Download)
            {
                notice = await DownloadModelAsync(context, cancellationToken);
                continue;
            }
            var selectedProjector = PickerFor(selected)!;
            if (selectedProjector.Error is { } selectionError)
            {
                notice = new PageNotice(selectionError, Error: true);
                continue;
            }
            try
            {
                SaveSelection(context, selected.Value, selectedProjector.Current.Value);
                notice = new PageNotice("The selection applies the next time the server starts.");
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                notice = new PageNotice(error.Message, Error: true);
            }
        }
    }

    private static async Task<PageNotice?> DownloadModelAsync(
        LauncherContext context, CancellationToken cancellationToken, bool emptyKit = false)
    {
        var presets = ModelCatalog.Presets
            .Select(preset => new PresetChoice($"{preset.Category}  ·  {preset.Name}  ·  {preset.Description}", preset))
            .Concat([new PresetChoice("Custom Hugging Face repository", null), PresetBack])
            .ToArray();
        PresetChoice? selected = null;
        PageNotice? notice = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TerminalUi.Begin("Models · Download", emptyKit
                ? "No chat models are installed. Choose a preset or a repository."
                : "Choose a preset or enter a Hugging Face repository.");
            if (notice is not null)
                TerminalUi.Notice(notice.Message, notice.Error);
            notice = null;
            selected = TerminalUi.Choose(presets, item => item.Label, PresetBack, initial: selected);
            if (selected == PresetBack) return null;

            var preset = selected.Preset;
            string repository = preset?.Repository ?? AnsiConsole.Prompt(
                new TextPrompt<string>(TerminalUi.PromptLabel("Hugging Face owner/name (Enter to go back)")).AllowEmpty()).Trim();
            if (repository.Length == 0) continue;

            try
            {
                var metadata = await AnsiConsole.Status().StartAsync(
                    TerminalUi.ProgressLabel("Reading model files from Hugging Face"),
                    _ => ModelCatalog.LoadAsync(repository, cancellationToken));

                var selection = PickFiles(metadata, preset);
                if (selection is not { } files) continue;
                var (model, projector) = files;

                var installation = await AnsiConsole.Status().StartAsync(TerminalUi.ProgressLabel("Preparing model import"), status =>
                    ModelDownload.InstallAsync(context.Root, metadata, model, projector,
                        message => status.Status(TerminalUi.ProgressLabel(message)), cancellationToken));
                var message = installation.Reused ? "Verified model already available." : "Model downloaded and verified.";
                bool useModel = TerminalUi.ConfirmInline(message + " Use it at the next server start?");
                if (useModel)
                    SaveSelection(context, installation.ModelPath, installation.ProjectorPath);
                return new PageNotice(useModel ? message + " Selected for the next server start." : message);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                notice = new PageNotice(error.Message, Error: true);
            }
        }
    }

    private static Choice[] InstalledChoices(LauncherContext context, PortableSettings settings)
    {
        string root = Path.Combine(context.Root, "models");
        var models = ListModels(root).ToArray();
        var duplicates = models.GroupBy(file => Path.GetFileName(file.Value), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return models
            .OrderByDescending(file => SamePath(context, settings.SelectedModel, file.Value))
            .ThenBy(file => file.Label, StringComparer.OrdinalIgnoreCase)
            .Select(file => duplicates.Contains(Path.GetFileName(file.Value))
                ? file with { Label = file.Label + "  ·  " + Path.GetRelativePath(root, Path.GetDirectoryName(file.Value)!) }
                : file)
            .ToArray();
    }

    private static ProjectorPicker LocalProjectors(LauncherContext context, PortableSettings settings, string model)
    {
        try
        {
            var projectors = Directory.EnumerateFiles(Path.GetDirectoryName(model)!, "*.gguf")
                .Where(path => ModelCatalog.IsProjector(Path.GetFileName(path)) &&
                               (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                .Select(path => new ProjectorChoice(Path.GetFileName(path), path, new FileInfo(path).Length))
                .OrderBy(option => option.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var knownProjector = ModelCatalog.Presets.FirstOrDefault(preset =>
                string.Equals(preset.Model, Path.GetFileName(model), StringComparison.OrdinalIgnoreCase))?.Projector;
            var preferred = SamePath(context, settings.SelectedModel, model)
                ? projectors.Find(option => SamePath(context, settings.SelectedProjector, option.Value))
                : projectors.Find(option => string.Equals(option.Name, knownProjector, StringComparison.OrdinalIgnoreCase));
            var choices = preferred is null
                ? projectors.Prepend(TextOnly)
                : projectors.Where(option => option != preferred).Prepend(TextOnly).Prepend(preferred);
            return new ProjectorPicker(choices.ToArray());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new ProjectorPicker([TextOnly], error.Message);
        }
    }

    private static IEnumerable<Choice> ListModels(string root)
    {
        if (!Directory.Exists(root))
            yield break;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true
        };
        foreach (var folder in Directory.EnumerateFiles(root, "*.gguf", options).GroupBy(path => Path.GetDirectoryName(path)!))
        {
            var names = new HashSet<string>(folder.Select(path => Path.GetFileName(path)), StringComparer.OrdinalIgnoreCase);
            foreach (var path in folder)
            {
                string name = Path.GetFileName(path);
                if (!ModelCatalog.IsModelEntry(name))
                    continue;
                var parts = ModelCatalog.ModelFiles(name, names);
                if (parts.Count > 0)
                {
                    long bytes = parts.Sum(part => new FileInfo(Path.Combine(folder.Key, part)).Length);
                    yield return new Choice($"{name}  ·  {ModelCatalog.FormatSize(bytes)}", path, bytes);
                }
            }
        }
    }

    private static (ModelVariant Model, ModelAsset? Projector)? PickFiles(ModelRepository metadata, ModelPreset? preset)
    {
        TerminalUi.Begin("Models · Files", metadata.Name);
        var recommendedModel = metadata.Models.FirstOrDefault(variant =>
            string.Equals(variant.Name, preset?.Model, StringComparison.OrdinalIgnoreCase));
        var recommendedProjector = metadata.Projectors.FirstOrDefault(file =>
            string.Equals(file.Name, preset?.Projector, StringComparison.OrdinalIgnoreCase));
        var projectors = metadata.Projectors
            .Where(file => file != recommendedProjector)
            .Select(file => new ProjectorChoice(file.Name, file.Name, file.Bytes))
            .Prepend(TextOnly);
        if (recommendedProjector is not null)
            projectors = projectors.Prepend(
                new ProjectorChoice(recommendedProjector.Name, recommendedProjector.Name, recommendedProjector.Bytes));
        var picker = new ProjectorPicker(projectors.ToArray());

        var variants = metadata.Models
            .OrderByDescending(variant => variant == recommendedModel)
            .ThenByDescending(variant => variant.Name.Contains("Q4_K_M", StringComparison.OrdinalIgnoreCase))
            .Select(variant => new Choice(
                $"{(variant == recommendedModel ? "★ " : "")}{ModelCatalog.FormatSize(variant.Bytes)}  ·  {variant.Name}",
                variant.Name, variant.Bytes))
            .Append(Back)
            .ToArray();

        Choice? model = null;
        while (true)
        {
            model = TerminalUi.Choose(variants, item => item.Label, Back,
                description: item => item == Back ? "Return to the catalog." : DescribeProjector(picker),
                initial: model,
                adjust: (item, direction) => item != Back && picker.Adjust(direction),
                selectedSidebar: (item, width, height) => item == Back
                    ? new Text("Return to the catalog")
                    : ModelDetails(item.Value, item.Bytes, picker, width, height),
                keepBody: true);
            if (model == Back) return null;
            var total = CombinedSize(model.Bytes, picker.Current);
            if (!TerminalUi.ConfirmInline($"Download {ModelCatalog.FormatSize(total)} and verify with Microsoft Defender?"))
                continue;

            var selectedModel = metadata.Models.Single(variant => variant.Name == model.Value);
            var selectedProjector = metadata.Projectors.FirstOrDefault(file => file.Name == picker.Current.Value);
            return (selectedModel, selectedProjector);
        }
    }

    private static IRenderable ModelDetails(string model, long bytes, ProjectorPicker picker, int width, int height)
    {
        if (picker.Error is not null)
            return new Text(TerminalUi.Clip(picker.Error, width), Style.Parse(TerminalUi.Error));
        var projector = picker.Current;
        var lines = new List<IRenderable>
        {
            DetailLine($"{ModelCatalog.FormatSize(bytes)}  ·  {model}", width),
            DetailLine($"Projector  {ProjectorDescription(projector)}", width),
            DetailLine($"Total  {ModelCatalog.FormatSize(CombinedSize(bytes, projector))}", width)
        };
        if (picker.HasOptions)
            lines.Add(DetailLine("← → Change projector", width));
        return new Rows(lines.Take(Math.Max(1, height)));
    }

    private static IRenderable DetailLine(string text, int width) =>
        new Text(TerminalUi.Clip(text, width), Style.Parse(TerminalUi.Primary));

    private static string DescribeProjector(ProjectorPicker picker) =>
        picker.Error ?? (picker.HasOptions ? "← → Projector  " : "Projector  ") +
        ProjectorDescription(picker.Current);

    private static string ProjectorDescription(ProjectorChoice projector) =>
        projector == TextOnly ? projector.Name : $"{ModelCatalog.FormatSize(projector.Bytes)}  ·  {projector.Name}";

    private static long CombinedSize(long modelBytes, ProjectorChoice projector) =>
        modelBytes > 0 && (projector == TextOnly || projector.Bytes > 0)
            ? modelBytes + projector.Bytes
            : 0;

    private static bool SamePath(LauncherContext context, string configured, string candidate) =>
        !string.IsNullOrEmpty(configured) &&
        string.Equals(Path.GetFullPath(configured, context.Root), candidate, StringComparison.OrdinalIgnoreCase);

    private static void SaveSelection(LauncherContext context, string model, string projector)
    {
        var current = context.LoadSettings();
        current.SelectedModel = Path.GetRelativePath(context.Root, model);
        current.SelectedProjector = projector.Length == 0 ? "" : Path.GetRelativePath(context.Root, projector);
        context.SaveSettings(current);
    }
}
