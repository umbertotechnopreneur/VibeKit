using Spectre.Console;

namespace PortableLocalChat;

internal static class Program
{
    private static int Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            TerminalUi.CancellationToken = cancellation.Token;
            if (args.Length > 0 && args[0] == "document-worker")
                return RunDocumentWorker(args, cancellation.Token);
            if (args.Length > 0 && args[0] == "internal-images")
                return RunImageWorker(args, cancellation.Token);

            var invocation = Parse(args);
            if (invocation.Command == "help")
            {
                WriteHelp();
                return 0;
            }

            var context = new LauncherContext(invocation.Root ?? FindKit());
            if (invocation.Command == "nuke")
            {
                var arguments = invocation.Arguments.Where(arg => arg != "--yes").ToArray();
                if (arguments.Length is < 1 or > 2 || !arguments[0].Equals("models", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Usage: nuke models [chat|creative|all] [--yes]");
                var scope = arguments.Length == 2 ? arguments[1].ToLowerInvariant() : "all";
                var confirmed = invocation.Arguments.Contains("--yes");
                StoragePage.NukeAsync(context, new ServerRuntime(context), scope, confirmed, cancellation.Token)
                    .GetAwaiter().GetResult();
                return 0;
            }
            if (invocation.Arguments.Length != 0)
                throw new ArgumentException($"Unexpected argument {invocation.Arguments[0]}. Run with --help.");
            if (invocation.Command == "build-ui")
            {
                WebUiBuild.PublishAsync(context, cancellation.Token).GetAwaiter().GetResult();
                return 0;
            }

            TerminalUi.Configure();
            var launcher = new LauncherApp(context);
            if (invocation.Command == "menu")
            {
                if (!TerminalUi.Interactive)
                    throw new InvalidOperationException("Open this launcher in a terminal or pass a command such as status.");
                TerminalUi.RunScreen(() => launcher.ShowAsync(cancellation.Token).GetAwaiter().GetResult());
            }
            else
            {
                launcher.ExecuteAsync(invocation.Command, cancellation.Token).GetAwaiter().GetResult();
            }
            return 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.Error.WriteLine("Cancelled.");
            return 130;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    private static (string? Root, string Command, string[] Arguments) Parse(string[] args)
    {
        string? root = null;
        string? command = null;
        var arguments = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.Equals("--root", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                root = args[++i];
            else if (arg is "-h" or "--help" or "/?")
                return (root, "help", []);
            else if (!arg.StartsWith("-", StringComparison.Ordinal) && command is null)
                command = arg.ToLowerInvariant();
            else if (command is not null)
                arguments.Add(arg);
            else
                throw new ArgumentException($"Unknown or incomplete argument {arg}. Run with --help.");
        }
        return (root, command ?? "menu", arguments.ToArray());
    }

    private static int RunDocumentWorker(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length != 3 || args[1] != "--directory")
            throw new ArgumentException("The document worker needs a directory.");
        return DocumentWorker.RunAsync(args[2], cancellationToken).GetAwaiter().GetResult();
    }

    private static int RunImageWorker(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length != 11)
            throw new ArgumentException("Invalid image worker arguments.");
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i += 2)
        {
            if (!options.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException("Duplicate image worker argument.");
        }
        return CreativeWorker.RunAsync(options["--root"], int.Parse(options["--chat-pid"]),
            int.Parse(options["--chat-port"]), options["--backend"], options["--model"], cancellationToken)
            .GetAwaiter().GetResult();
    }

    private static string FindKit()
    {
        foreach (var candidate in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var directory = new DirectoryInfo(candidate); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "settings.json"))
                    && Directory.Exists(Path.Combine(directory.FullName, "artifacts")))
                    return directory.FullName;
            }
        }
        throw new InvalidOperationException("No portable kit found. Pass --root with the path to the kit.");
    }

    private static void WriteHelp()
    {
        Console.WriteLine("Portable Local Chat");
        Console.WriteLine("Usage: PortableLocalChat.exe [--root <folder>] [command]");
        Console.WriteLine("Commands: open, start, stop, restart, status, chat, api, folder");
        Console.WriteLine("open starts the server if needed and opens the browser when ready");
        Console.WriteLine("Interactive: menu, models, images, setup, settings, diagnostics, storage");
        Console.WriteLine("Storage size report: size");
        Console.WriteLine("Delete weights: nuke models [chat|creative|all] [--yes]");
        Console.WriteLine("Development: build-ui");
    }
}
