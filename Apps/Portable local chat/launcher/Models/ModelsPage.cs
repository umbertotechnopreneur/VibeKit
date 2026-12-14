using Spectre.Console;

namespace PortableLocalChat;

internal static class ModelsPage
{
    private sealed record Choice(string Label, string Value);
    private sealed record PresetChoice(string Label, ModelPreset? Preset);
    private sealed record PageNotice(string Message, bool Error = false);
    private static readonly Choice Back = new("Back", "");
    private static readonly PresetChoice PresetBack = new("Back", null);

    internal static async Task ShowAsync(LauncherContext context, CancellationToken cancellationToken)
    {
        PageNotice? notice = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            TerminalUi.Begin("Models", "The selected chat model and projector apply at the next server start.");
            var settings = context.LoadSettings();
            TerminalUi.Detail("Model", Path.GetFileName(settings.SelectedModel));
            TerminalUi.Detail("Projector", Path.GetFileName(settings.SelectedProjector));
            if (notice is not null)
                TerminalUi.Notice(notice.Message, notice.Error);
            var selected = TerminalUi.Choose(
                [new Choice("Choose an installed model", "local"), new Choice("Download a chat model", "download"), Back],
                item => item.Label, Back);
            if (selected == Back)
                return;
            notice = selected.Value == "download"
                ? await DownloadModelAsync(context, cancellationToken)
                : SelectLocal(context, settings);
        }
    }

    private static async Task<PageNotice?> DownloadModelAsync(LauncherContext context, CancellationToken cancellationToken)
    {
        TerminalUi.Begin("Download a chat model", "Vision models use a matching projector. Image generation models are configured separately.");
        var presets = ModelCatalog.Presets
            .Select(preset => new PresetChoice($"{preset.Category}  ·  {preset.Name}  ·  {preset.Description}", preset))
            .Concat([new PresetChoice("Custom Hugging Face repository", null), PresetBack]);
        var selected = TerminalUi.Choose(presets, item => item.Label, PresetBack);
        if (selected == PresetBack)
            return null;

        var preset = selected.Preset;
        string repository = preset?.Repository ?? AnsiConsole.Prompt(
            new TextPrompt<string>("Hugging Face owner/name (Enter to go back)").AllowEmpty()).Trim();
        if (repository.Length == 0)
            return null;

        try
        {
            var metadata = await AnsiConsole.Status().StartAsync(
                "Reading model files from Hugging Face",
                _ => ModelCatalog.LoadAsync(repository, cancellationToken));

            var modelChoice = PickFiles(metadata, preset);
            if (modelChoice is not { } selection)
                return null;

            var model = selection.Model;
            var projector = selection.Projector;
            TerminalUi.Begin("Confirm model download");
            TerminalUi.Detail("Repository", metadata.Name);
            TerminalUi.Detail("Model", $"{model.Name}  ·  {ModelCatalog.FormatSize(model.Bytes)}");
            TerminalUi.Detail("Projector", projector is null ? "None" : $"{projector.Name}  ·  {ModelCatalog.FormatSize(projector.Bytes)}");
            long total = model.Bytes > 0 && (projector is null || projector.Bytes > 0)
                ? model.Bytes + (projector?.Bytes ?? 0)
                : 0;
            TerminalUi.Detail("Total", ModelCatalog.FormatSize(total));
            if (!TerminalUi.Confirm("Download and verify these files with Microsoft Defender?"))
                return null;

            var installation = await AnsiConsole.Status().StartAsync("Preparing model import", status =>
                ModelDownload.InstallAsync(context.Root, metadata, model, projector,
                    message => status.Status(Markup.Escape(message)), cancellationToken));
            bool useModel = TerminalUi.Confirm(installation.Reused ? "Use the verified local copy at the next start?" : "Use this model at the next start?");
            if (useModel)
                SaveSelection(context, installation.ModelPath, installation.ProjectorPath);
            var message = installation.Reused ? "Verified model already available." : "Model downloaded and verified.";
            return new PageNotice(useModel ? message + " Selected for the next server start." : message);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new PageNotice(error.Message, Error: true);
        }
    }

    private static PageNotice? SelectLocal(LauncherContext context, PortableSettings settings)
    {
        TerminalUi.Begin("Installed models", "Select a GGUF from the portable models folder.");
        string root = Path.Combine(context.Root, "models");
        try
        {
            var models = ListModels(root).ToArray();
            if (models.Length == 0)
                return new PageNotice("No GGUF models found. Download a chat model or copy one into the models folder.");
            var duplicates = models.GroupBy(file => Path.GetFileName(file.Value), StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var choices = models
                .OrderByDescending(file => SamePath(context, settings.SelectedModel, file.Value))
                .ThenBy(file => file.Label, StringComparer.OrdinalIgnoreCase)
                .Select(file => duplicates.Contains(Path.GetFileName(file.Value))
                    ? file with { Label = file.Label + "  ·  " + Path.GetRelativePath(root, Path.GetDirectoryName(file.Value)!) }
                    : file)
                .Append(Back);
            var model = TerminalUi.Choose(choices, item => item.Label, Back);
            if (model == Back)
                return null;

            var projectors = Directory.EnumerateFiles(Path.GetDirectoryName(model.Value)!, "*.gguf")
                .Where(path => ModelCatalog.IsProjector(Path.GetFileName(path)) &&
                               (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                .ToArray();
            string projector = "";
            if (projectors.Length > 0)
            {
                var compatible = ModelCatalog.Presets.FirstOrDefault(preset =>
                    string.Equals(preset.Model, Path.GetFileName(model.Value), StringComparison.OrdinalIgnoreCase))?.Projector;
                var ordered = projectors
                    .OrderByDescending(path => SamePath(context, settings.SelectedProjector, path))
                    .ThenByDescending(path => string.Equals(Path.GetFileName(path), compatible, StringComparison.OrdinalIgnoreCase))
                    .ThenBy(path => path, StringComparer.OrdinalIgnoreCase);
                TerminalUi.Begin("Vision projector", "Choose the matching projector from this model folder.");
                var textOnly = new Choice("Text only", "");
                var selected = TerminalUi.Choose(
                    ordered.Select(path => new Choice(Path.GetFileName(path), path)).Concat([textOnly, Back]),
                    item => item.Label, Back);
                if (selected == Back)
                    return null;
                projector = selected.Value;
            }
            SaveSelection(context, model.Value, projector);
            return new PageNotice("The selection applies the next time the server starts.");
        }
        catch (Exception error)
        {
            return new PageNotice(error.Message, Error: true);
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
                    yield return new Choice($"{name}  ·  {ModelCatalog.FormatSize(bytes)}", path);
                }
            }
        }
    }

    private static (ModelVariant Model, ModelAsset? Projector)? PickFiles(ModelRepository metadata, ModelPreset? preset)
    {
        TerminalUi.Begin("Model files", metadata.Name);
        var recommendedModel = metadata.Models.FirstOrDefault(variant =>
            string.Equals(variant.Name, preset?.Model, StringComparison.OrdinalIgnoreCase));
        var recommendedProjector = metadata.Projectors.FirstOrDefault(file =>
            string.Equals(file.Name, preset?.Projector, StringComparison.OrdinalIgnoreCase));
        if (recommendedModel is not null && (string.IsNullOrEmpty(preset?.Projector) || recommendedProjector is not null))
        {
            var usePreset = new Choice("Use the recommended files", "recommended");
            var chooseFiles = new Choice("Choose the quantization and projector", "custom");
            var answer = TerminalUi.Choose([usePreset, chooseFiles, Back], item => item.Label, Back);
            if (answer == Back)
                return null;
            if (answer == usePreset)
                return (recommendedModel, recommendedProjector);
        }

        var model = TerminalUi.Choose(metadata.Models
                .OrderByDescending(variant => variant == recommendedModel)
                .ThenByDescending(variant => variant.Name.Contains("Q4_K_M", StringComparison.OrdinalIgnoreCase))
                .Select(variant => new Choice($"{variant.Name}  ·  {ModelCatalog.FormatSize(variant.Bytes)}", variant.Name))
                .Append(Back),
            item => item.Label, Back);
        if (model == Back)
            return null;
        var selectedModel = metadata.Models.Single(variant => variant.Name == model.Value);

        if (metadata.Projectors.Count == 0)
            return (selectedModel, null);
        TerminalUi.Begin("Vision projector", "Choose the matching file from the same repository.");
        var textOnly = new Choice("Text only", "");
        var projector = TerminalUi.Choose(metadata.Projectors
                .OrderByDescending(file => file == recommendedProjector)
                .Select(file => new Choice($"{file.Name}  ·  {ModelCatalog.FormatSize(file.Bytes)}", file.Name))
                .Concat([textOnly, Back]),
            item => item.Label, Back);
        return projector == Back ? null : (selectedModel, metadata.Projectors.FirstOrDefault(file => file.Name == projector.Value));
    }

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
