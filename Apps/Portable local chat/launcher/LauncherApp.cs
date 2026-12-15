using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace PortableLocalChat;

internal sealed class LauncherApp(LauncherContext context)
{
    private readonly ServerRuntime server = new(context);

    private enum Action
    {
        Start, Refresh, OpenChat, Stop, Restart, Models, Images, Setup, Settings, Storage, Status, Folder, Exit
    }

    public async Task ShowAsync(CancellationToken cancellationToken)
    {
        string? notice = null;
        var error = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            var settings = context.LoadSettings();
            var status = await server.GetStatusAsync(cancellationToken);
            TerminalUi.Begin("Overview");
            if (notice is not null)
                TerminalUi.Notice(notice, error);
            else if (status.Detail is not null && status.State is ServerState.Failed or ServerState.Unmanaged)
                TerminalUi.Notice(status.Detail, error: true);
            notice = null;
            error = false;

            var actions = new List<Action>();
            if (status.Running)
                actions.AddRange([status.Ready ? Action.OpenChat : Action.Refresh, Action.Stop, Action.Restart]);
            else
                actions.Add(Action.Start);
            actions.AddRange([Action.Models, Action.Images, Action.Setup, Action.Settings, Action.Storage, Action.Status, Action.Folder, Action.Exit]);
            var action = TerminalUi.Choose(actions, Label, Action.Exit, Describe,
                width => LocalServerPanel(settings, status, width));
            if (action == Action.Exit)
                return;
            try
            {
                switch (action)
                {
                    case Action.Start:
                        if (settings.SelectedModel.Length == 0)
                        {
                            await ModelsPage.ShowAsync(context, cancellationToken);
                            break;
                        }
                        await RunLifecycleAsync("Starting server", server.StartAsync, cancellationToken);
                        notice = server.LastWarning;
                        break;
                    case Action.Stop:
                        await RunLifecycleAsync("Stopping server", server.StopAsync, cancellationToken);
                        break;
                    case Action.Restart:
                        await RunLifecycleAsync("Restarting server", server.RestartAsync, cancellationToken);
                        notice = server.LastWarning;
                        break;
                    case Action.Refresh:
                        break;
                    case Action.OpenChat:
                        await OpenChatAsync(cancellationToken);
                        break;
                    case Action.Models:
                        await ModelsPage.ShowAsync(context, cancellationToken);
                        break;
                    case Action.Images:
                        await SetupPage.ShowImagesAsync(context, cancellationToken);
                        break;
                    case Action.Setup:
                        await SetupPage.ShowAsync(context, cancellationToken);
                        break;
                    case Action.Settings:
                        LocalPages.Settings(context, cancellationToken);
                        break;
                    case Action.Storage:
                        await StoragePage.ShowAsync(context, server, cancellationToken);
                        break;
                    case Action.Status:
                        await LocalPages.StatusAndConnectionAsync(context, settings, status, cancellationToken);
                        break;
                    case Action.Folder:
                        Open(context.Root);
                        break;
                }
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                notice = failure.Message;
                error = true;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    public async Task ExecuteAsync(string command, CancellationToken cancellationToken)
    {
        switch (command)
        {
            case "start":
                await server.StartAsync(cancellationToken);
                await WriteStatusAsync(cancellationToken);
                break;
            case "stop":
                await server.StopAsync(cancellationToken);
                await WriteStatusAsync(cancellationToken);
                break;
            case "restart":
                await server.RestartAsync(cancellationToken);
                await WriteStatusAsync(cancellationToken);
                break;
            case "status":
                await WriteStatusAsync(cancellationToken);
                break;
            case "chat":
                await OpenChatAsync(cancellationToken);
                break;
            case "open":
                await StartAndOpenChatAsync(cancellationToken);
                break;
            case "folder":
                Open(context.Root);
                break;
            case "api":
                LocalPages.Api(context.LoadSettings(), await server.GetStatusAsync(cancellationToken));
                break;
            case "models":
                RunPage(() => ModelsPage.ShowAsync(context, cancellationToken));
                break;
            case "images":
                RunPage(() => SetupPage.ShowImagesAsync(context, cancellationToken));
                break;
            case "storage":
                RunPage(() => StoragePage.ShowAsync(context, server, cancellationToken));
                break;
            case "size":
                await StoragePage.PrintUsageAsync(context, cancellationToken);
                break;
            case "setup":
                RunPage(() => SetupPage.ShowAsync(context, cancellationToken));
                break;
            case "settings":
                RunPage(() =>
                {
                    LocalPages.Settings(context, cancellationToken);
                    return Task.CompletedTask;
                });
                break;
            case "diagnostics":
                RunPage(async () =>
                {
                    var settings = context.LoadSettings();
                    var status = await server.GetStatusAsync(cancellationToken);
                    await LocalPages.StatusAndConnectionAsync(context, settings, status, cancellationToken);
                });
                break;
            default:
                throw new ArgumentException($"Unknown command {command}. Run with --help.");
        }
    }

    private static void RunPage(Func<Task> action)
    {
        if (!TerminalUi.Interactive)
            throw new InvalidOperationException("This page needs an interactive terminal.");
        TerminalUi.RunScreen(() => action().GetAwaiter().GetResult());
    }

    private static Task RunLifecycleAsync(string label, Func<CancellationToken, Task> action, CancellationToken token)
    {
        TerminalUi.Begin(label);
        return AnsiConsole.Status().AutoRefresh(true).StartAsync(TerminalUi.ProgressLabel(label), _ => action(token));
    }

    private static string Label(Action action) => action switch
    {
        Action.Start => "▶️ Start server",
        Action.Refresh => "↻ Refresh status",
        Action.OpenChat => "🌐 Open chat",
        Action.Stop => "⏹️ Stop server",
        Action.Restart => "🔄 Restart server",
        Action.Models => "🧠 Chat models",
        Action.Images => "🎨 Creative models",
        Action.Setup => "🧩 Setup",
        Action.Settings => "⚙️ Settings",
        Action.Storage => "💾 Storage",
        Action.Status => "🔌 Status and connection",
        Action.Folder => "📂 Open kit folder",
        _ => "🚪 Exit"
    };

    private static string Describe(Action action) => action switch
    {
        Action.Start => "Start the local server with the selected chat model.",
        Action.Refresh => "Check whether the local chat model is ready.",
        Action.OpenChat => "Open the running chat in your browser.",
        Action.Stop => "Stop the chat server and its local services.",
        Action.Restart => "Restart the server with the current model and settings.",
        Action.Models => "Choose an installed GGUF or download a chat model and its image projector.",
        Action.Images => "Choose, download or configure Stable Diffusion XL, FLUX or Ideogram.",
        Action.Setup => "Install runtimes and document tools, or export a portable kit.",
        Action.Settings => "Change the backend, context, port and document folder.",
        Action.Storage => "See what takes up space and preview model cleanup.",
        Action.Status => "View hardware, copy API details and read the latest server log.",
        Action.Folder => "Open this portable kit in File Explorer.",
        _ => "Close the launcher. A running server stays on."
    };

    private static IRenderable LocalServerPanel(PortableSettings settings, ServerStatus status, int width)
    {
        var stateColor = status.State switch
        {
            ServerState.Ready => TerminalUi.Success,
            ServerState.Failed => TerminalUi.Error,
            _ => TerminalUi.Warning
        };
        var runtime = $"[bold {stateColor}]● {status.State}[/]";
        if (status.State is ServerState.Ready or ServerState.Starting)
            runtime += $"  [{TerminalUi.Muted}]127.0.0.1:{status.Port}[/]";
        var selected = Path.GetFileName(settings.SelectedModel);
        var active = status.Running ? Path.GetFileName(status.Model) : selected;
        if (string.IsNullOrEmpty(active))
            active = "No model selected";
        var creative = settings.CreativeEnabled
            ? SetupInventory.CreativeModelName(settings.CreativeModel)
            : "Off";
        var rows = new List<IRenderable>
        {
            new Markup(runtime),
            new Markup($"[{TerminalUi.Muted}]🧠 Chat model[/]"),
            new Markup($"[bold {TerminalUi.Primary}]{TerminalUi.Escape(TerminalUi.Clip(active, Math.Max(8, width - 5)))}[/]"),
            new Markup($"[{TerminalUi.Muted}]🎨 Next image model[/]  [{TerminalUi.Secondary}]{creative}[/]"),
            new Markup($"[{TerminalUi.Muted}]⚙️ Next start[/]  [{TerminalUi.Primary}]{settings.RuntimeBackend.ToUpperInvariant()} · {settings.ContextSize:N0} tokens[/]")
        };
        if (status.Running && !string.Equals(active, selected, StringComparison.OrdinalIgnoreCase))
            rows.Add(new Markup($"[{TerminalUi.Muted}]Next chat model[/] {TerminalUi.Escape(TerminalUi.Clip(selected ?? "—", Math.Max(8, width - 22)))}"));
        return TerminalUi.Frame(new Rows(rows), "Local server");
    }

    private async Task WriteStatusAsync(CancellationToken cancellationToken)
    {
        var status = await server.GetStatusAsync(cancellationToken);
        Console.WriteLine(status.State is ServerState.Ready or ServerState.Starting
            ? $"{status.State} at http://127.0.0.1:{status.Port}"
            : status.State.ToString());
        if (status.Running && !string.IsNullOrEmpty(status.Model))
            Console.WriteLine($"Model: {Path.GetFileName(status.Model)}");
        if (!string.IsNullOrEmpty(status.Detail))
            Console.WriteLine(status.Detail);
        if (!string.IsNullOrEmpty(server.LastWarning))
            Console.Error.WriteLine(server.LastWarning);
    }

    private async Task OpenChatAsync(CancellationToken cancellationToken)
    {
        var status = await server.GetStatusAsync(cancellationToken);
        if (!status.Ready)
            throw new InvalidOperationException(status.Detail ?? "Start the server before opening chat.");
        Open($"http://127.0.0.1:{status.Port}");
    }

    private async Task StartAndOpenChatAsync(CancellationToken cancellationToken)
    {
        await server.EnsureStartedAsync(cancellationToken);
        var status = await server.GetStatusAsync(cancellationToken);
        if (status.State == ServerState.Starting)
        {
            Console.WriteLine("Waiting for the local model…");
            var started = Stopwatch.GetTimestamp();
            do
            {
                await Task.Delay(TimeSpan.FromMilliseconds(850), cancellationToken);
                status = await server.GetStatusAsync(cancellationToken);
            } while (status.State == ServerState.Starting &&
                     Stopwatch.GetElapsedTime(started) < TimeSpan.FromMinutes(3));
        }

        if (status.State == ServerState.Starting)
            throw new InvalidOperationException("The local model is still loading. It will keep loading in the background. Open the portal again when it is ready.");
        if (!status.Ready)
            throw new InvalidOperationException(status.Detail ?? "The local server stopped before chat could open.");
        Open($"http://127.0.0.1:{status.Port}");
    }

    private static void Open(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
}
