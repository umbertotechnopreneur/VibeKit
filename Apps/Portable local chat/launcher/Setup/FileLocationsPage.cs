using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace PortableLocalChat;

internal static class FileLocationsPage
{
    public static async Task ShowAsync(LauncherContext context, CreativeModelFiles model, string backend,
        CancellationToken cancellationToken)
    {
        TerminalUi.Begin("File locations", $"🎨 {model.Name}  ·  {backend.ToUpperInvariant()}");
        var files = model.Required.ToArray();
        var selected = 0;
        var showFullPath = false;
        string? feedback = null;

        var top = TerminalUi.CurrentRow();
        await TerminalUi.RunInteractionAsync(top, async () =>
        {
            void Render()
            {
                var file = files[selected];
                var canOpen = ParentExists(file.Path);
                var keys = new List<string>
                {
                    TerminalUi.Key("↑ ↓", "Move"),
                    TerminalUi.Key("Enter", showFullPath ? "Short path" : "Full path"),
                    TerminalUi.Key("C", "Copy path")
                };
                if (canOpen) keys.Add(TerminalUi.Key("O", "Open folder"));
                keys.Add(TerminalUi.Key("Esc", "Back"));

                var content = new Rows(
                    TerminalUi.Frame(BuildFileList(files, selected), $"Components · {files.Count(item => item.Present)}/{files.Length} ready"),
                    new Text(""),
                    TerminalUi.Frame(RenderPath(context, file, showFullPath), showFullPath ? "Full path" : "Path relative to this kit"));
                TerminalUi.DrawInteraction(top, content, string.Join("   ", keys), feedback ?? Describe(file, canOpen));
            }

            Render();
            while (true)
            {
                var key = await TerminalUi.ReadKeyAsync(Render, cancellationToken);
                if (key is null || key.Value.Key == ConsoleKey.Escape)
                    return true;

                var file = files[selected];
                switch (key.Value.Key)
                {
                    case ConsoleKey.UpArrow:
                    case ConsoleKey.DownArrow:
                        selected = Math.Clamp(selected + (key.Value.Key == ConsoleKey.UpArrow ? -1 : 1), 0, files.Length - 1);
                        showFullPath = false;
                        feedback = null;
                        break;
                    case ConsoleKey.Enter:
                        showFullPath = !showFullPath;
                        feedback = null;
                        break;
                    case ConsoleKey.C when key.Value.Modifiers == 0:
                        feedback = TryAction(() => LocalPages.Copy(file.Path), "Full path copied.");
                        break;
                    case ConsoleKey.O when key.Value.Modifiers == 0 && ParentExists(file.Path):
                        var folder = Path.GetDirectoryName(file.Path)!;
                        feedback = TryAction(() => Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose(),
                            "Folder opened in File Explorer.");
                        break;
                    default:
                        continue;
                }
                Render();
            }
        });
    }

    private static IRenderable BuildFileList(SetupFile[] files, int selected)
    {
        string[] icons = ["⚡", "📦", "🖼️", "🧠"];
        var width = AnsiConsole.Profile.Width;
        var showFileNames = width >= 78;
        var grid = new Grid().AddColumn().AddColumn();
        if (showFileNames) grid.AddColumn();
        for (var i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var current = i == selected;
            var label = new Text((current ? "› " : "  ") + icons[i] + " " + file.Label,
                Style.Parse(current ? $"bold {TerminalUi.Background} on {TerminalUi.Accent}" : TerminalUi.Primary));
            var state = file.Present ? $"[{TerminalUi.Success}]● Ready[/]" : $"[{TerminalUi.Warning}]○ Missing[/]";
            var status = new Markup("   " + state);
            if (showFileNames)
            {
                var name = TerminalUi.Clip(Path.GetFileName(file.Path), width - 44);
                grid.AddRow(label, status, new Text("   " + name, Style.Parse(TerminalUi.Muted)));
            }
            else
            {
                grid.AddRow(label, status);
            }
        }
        return grid;
    }

    private static IRenderable RenderPath(LauncherContext context, SetupFile file, bool showFullPath)
    {
        var path = showFullPath ? file.Path : context.ToKitPath(file.Path);
        var width = Math.Max(8, AnsiConsole.Profile.Width - 9);
        var shortWidth = Math.Min(width, 74);
        if (!showFullPath && new Segment(path).CellCount() > shortWidth)
        {
            var separator = Path.DirectorySeparatorChar;
            var first = path.Split(separator, 2)[0];
            path = TerminalUi.Clip($"{first}{separator}…{separator}{Path.GetFileName(path)}", shortWidth);
        }
        return new Text(TerminalUi.Plain(path), Style.Parse(TerminalUi.Primary)) { Overflow = Overflow.Fold };
    }

    private static bool ParentExists(string path) => Directory.Exists(Path.GetDirectoryName(path));

    private static string Describe(SetupFile file, bool canOpen)
    {
        if (file.Present)
            return $"{file.Label} is ready. Copy its full path or open its folder.";
        if (canOpen)
            return $"{file.Label} is missing. This is where Setup will place it.";
        return $"{file.Label} is missing. Setup will create its target folder.";
    }

    private static string TryAction(Action action, string success)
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
}
