using System.Diagnostics;
using Spectre.Console;

namespace PortableLocalChat;

internal static class SetupPage
{
    private enum SetupChoice { Images, Runtime, Documents, Export, Back }
    private enum ModelChoice { Activate, Download, Terms, Paths, Back }
    private enum DownloadChoice { Cancel, Start }

    private sealed record Feedback(string Message, bool Error = false);

    public static async Task ShowAsync(LauncherContext context, CancellationToken cancellationToken)
    {
        Feedback? feedback = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TerminalUi.Begin("Setup");
            ShowFeedback(feedback);
            feedback = null;
            var choice = TerminalUi.Choose(
                new[] { SetupChoice.Images, SetupChoice.Runtime, SetupChoice.Documents, SetupChoice.Export, SetupChoice.Back },
                option => option switch
                {
                    SetupChoice.Images => "🎨 Creative models",
                    SetupChoice.Runtime => "⚡ CPU and CUDA runtimes",
                    SetupChoice.Documents => "📄 OCR and background repair",
                    SetupChoice.Export => "📦 Export portable kit",
                    _ => "↩ Back"
                },
                SetupChoice.Back,
                option => option switch
                {
                    SetupChoice.Images => "Choose and manage Stable Diffusion XL, FLUX or Ideogram.",
                    SetupChoice.Runtime => "Check or install the CPU and NVIDIA CUDA runtimes.",
                    SetupChoice.Documents => "Install local tools for text recognition and image repair.",
                    SetupChoice.Export => "Create a clean portable kit in a new folder.",
                    _ => "Return to the overview."
                });
            try
            {
                switch (choice)
                {
                    case SetupChoice.Images:
                        await ShowImagesAsync(context, cancellationToken);
                        break;
                    case SetupChoice.Runtime:
                        await ShowComponentsAsync(context, true, cancellationToken);
                        break;
                    case SetupChoice.Documents:
                        await ShowComponentsAsync(context, false, cancellationToken);
                        break;
                    case SetupChoice.Export:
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
        Feedback? feedback = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var settings = context.LoadSettings();
            var models = SetupInventory.CreativeModelIds.ToDictionary(
                id => id, id => SetupInventory.GetCreativeModel(context.Root, settings.RuntimeBackend, id));
            TerminalUi.Begin("Creative models");
            TerminalUi.Detail("Backend", settings.RuntimeBackend.ToUpperInvariant());
            TerminalUi.Detail("Next chat start", settings.CreativeEnabled
                ? models[settings.CreativeModel].Name
                : "Image service disabled");
            ShowFeedback(feedback);
            feedback = null;
            AnsiConsole.WriteLine();

            var choices = models.Keys.ToList();
            if (settings.CreativeEnabled)
                choices.Add("disable");
            choices.Add("back");
            var choice = TerminalUi.Choose(choices, option => option switch
            {
                "disable" => "⏹️ Disable creative images",
                "back" => "↩ Back",
                _ => CreativeLabel(models[option])
            }, "back", option => option switch
            {
                "disable" => "Stop the image worker and disable it for the next chat session.",
                "back" => "Return to the previous screen.",
                _ => $"Check the files and settings for {models[option].Name}."
            });

            if (choice == "back")
                return;
            try
            {
                if (choice == "disable")
                {
                    settings = context.LoadSettings();
                    settings.CreativeEnabled = false;
                    context.SaveSettings(settings);
                    try
                    {
                        new ServerCompanions(context).StopCreative(cancellationToken);
                        feedback = new Feedback("Creative images disabled.");
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        feedback = new Feedback($"Creative images are disabled for the next start. {error.Message}", true);
                    }
                }
                else
                {
                    feedback = await ShowCreativeModelAsync(context, choice, cancellationToken);
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                feedback = new Feedback(error.Message, true);
            }
        }
    }

    private static string CreativeLabel(CreativeModelFiles files) =>
        $"{(files.Id == "ideogram" ? "🎨" : "⚡")} {files.Name}   ·   {(files.IsPresent ? "Ready" : "Download required")}";

    private static async Task<Feedback?> ShowCreativeModelAsync(
        LauncherContext context, string model, CancellationToken cancellationToken)
    {
        Feedback? feedback = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var settings = context.LoadSettings();
            var files = SetupInventory.GetCreativeModel(context.Root, settings.RuntimeBackend, model);
            var plan = CreativeModelDownload.Plan(context.Root, settings.RuntimeBackend, files);
            var active = settings.CreativeEnabled && settings.CreativeModel == files.Id;
            TerminalUi.Begin(files.Name, $"🎨 Creative model  ·  {settings.RuntimeBackend.ToUpperInvariant()}");
            var required = files.Required.ToArray();
            var grid = new Grid().AddColumn().AddColumn();
            foreach (var file in required)
            {
                var status = file.Present
                    ? $"[{TerminalUi.Success}]● Ready[/]"
                    : $"[{TerminalUi.Warning}]○ Missing[/]";
                grid.AddRow(new Markup($"[{TerminalUi.Primary}]{TerminalUi.Escape(file.Label)}[/]"),
                    new Markup("  " + status));
            }
            TerminalUi.Section(grid, $"Components · {required.Count(file => file.Present)}/{required.Length} ready");
            if (files.Problem is not null)
                TerminalUi.Notice(files.Problem, error: true);
            if (active)
                TerminalUi.Notice("✓ Selected for next start");
            ShowFeedback(feedback);
            feedback = null;

            var choices = new List<ModelChoice>();
            if (files.IsPresent && !active)
                choices.Add(ModelChoice.Activate);
            else if (!files.IsPresent && files.Problem is null)
                choices.Add(ModelChoice.Download);
            choices.Add(ModelChoice.Terms);
            choices.Add(ModelChoice.Paths);
            choices.Add(ModelChoice.Back);
            var choice = TerminalUi.Choose(choices, option => option switch
            {
                ModelChoice.Activate => "✅ Use this model on next start",
                ModelChoice.Download => $"📥 Download missing files   ·   {FormatSize(plan.Bytes)}",
                ModelChoice.Terms => "📜 Model and license",
                ModelChoice.Paths => "📂 File locations",
                _ => "↩ Back"
            }, ModelChoice.Back, option => option switch
            {
                ModelChoice.Activate => "Select this model for the next chat session.",
                ModelChoice.Download => "Review the size and license before starting the transfer.",
                ModelChoice.Terms => "Open the model page and license in your browser.",
                ModelChoice.Paths => "Inspect component locations and copy their paths.",
                _ => "Return to creative models."
            });

            if (choice == ModelChoice.Back)
                return null;
            try
            {
                if (choice == ModelChoice.Activate)
                {
                    settings.CreativeModel = files.Id;
                    settings.CreativeEnabled = true;
                    context.SaveSettings(settings);
                    return new Feedback($"{files.Name} will be used the next time chat starts.");
                }
                if (choice == ModelChoice.Terms)
                {
                    OpenBrowser(CreativeModelDownload.TermsFor(files));
                    continue;
                }
                if (choice == ModelChoice.Paths)
                {
                    await FileLocationsPage.ShowAsync(context, files, settings.RuntimeBackend, cancellationToken);
                    continue;
                }

                TerminalUi.Begin("Download", files.Name);
                TerminalUi.Section(new Markup($"[bold {TerminalUi.Accent}]📥 {FormatSize(plan.Bytes)}[/]  [{TerminalUi.Muted}]from Hugging Face and GitHub[/]"), "Download size");
                TerminalUi.Detail("Model terms", CreativeModelDownload.TermsFor(files));
                if (SetupInventory.IsCuda(settings.RuntimeBackend) && !files.Executable.Present)
                    TerminalUi.Detail("NVIDIA runtime terms", "https://docs.nvidia.com/cuda/eula/index.html");
                TerminalUi.Detail("File verification", "SHA-256 and Microsoft Defender");
                AnsiConsole.WriteLine();
                if (TerminalUi.Choose(Enum.GetValues<DownloadChoice>(), option => option == DownloadChoice.Start
                    ? "📥 Accept terms and start download"
                    : "↩ Cancel", DownloadChoice.Cancel) != DownloadChoice.Start)
                    continue;
                await AnsiConsole.Status().StartAsync("Preparing download", async status =>
                    await CreativeModelDownload.InstallAsync(plan,
                        message => status.Status(TerminalUi.Escape(message)), cancellationToken));
                feedback = new Feedback("Download complete. Choose Use this model on next start to enable it.");
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                feedback = new Feedback(error.Message, true);
            }
        }
    }

    private static async Task ShowComponentsAsync(
        LauncherContext context, bool runtimes, CancellationToken cancellationToken)
    {
        Feedback? feedback = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var components = KitComponentCatalog.List(context.Root, runtimes);
            TerminalUi.Begin(runtimes ? "Chat runtime" : "Document tools");
            foreach (var component in components)
                TerminalUi.Detail(component.Name, SetupInventory.DescribeFiles(component.Destination, component.Required));
            ShowFeedback(feedback);
            feedback = null;
            AnsiConsole.WriteLine();

            var labels = components.ToDictionary(component => component.Id, component => component);
            var options = components
                .Where(component => SetupInventory.DescribeFiles(component.Destination, component.Required) != "Present")
                .Select(component => component.Id)
                .Append("back");
            var choice = TerminalUi.Choose(options,
                id => id == "back" ? "Back" : $"Install {labels[id].Name}", "back");
            if (choice == "back")
                return;

            var selected = labels[choice];
            try
            {
                TerminalUi.Detail("Destination", context.ToKitPath(selected.Destination));
                TerminalUi.Detail("Download", FormatSize(selected.Assets.Sum(asset => asset.Bytes)));
                if (selected.Id == "cuda")
                    TerminalUi.Detail("NVIDIA runtime terms", "https://docs.nvidia.com/cuda/eula/index.html");
                if (!TerminalUi.Confirm("Download and install these files with a targeted Microsoft Defender scan?"))
                    continue;
                await AnsiConsole.Status().StartAsync("Preparing download", async status =>
                    await KitComponentCatalog.InstallAsync(context.Root, selected,
                        message => status.Status(TerminalUi.Escape(message)), cancellationToken));
                feedback = new Feedback($"{selected.Name} is ready.");
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                feedback = new Feedback(error.Message, true);
            }
        }
    }

    private static Feedback? Export(LauncherContext context, CancellationToken cancellationToken)
    {
        TerminalUi.Begin("Export portable kit",
            "Includes the launcher, local web UI and licenses. Install a runtime and model from Setup on the destination PC.");
        TerminalUi.Detail("Prerequisite", ".NET 10 Runtime for Windows x64 on the destination PC");
        var destination = AnsiConsole.Prompt(new TextPrompt<string>("New destination folder [grey](Enter to go back)[/]")
            .AllowEmpty()).Trim().Trim('"');
        if (destination.Length == 0)
            return null;

        var path = PortableKitExport.Create(context, destination, cancellationToken);
        return new Feedback($"Portable kit created at {path}");
    }

    private static void OpenBrowser(string url)
    {
        using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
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
