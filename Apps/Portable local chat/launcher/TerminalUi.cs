using System.Globalization;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace PortableLocalChat;

internal static class TerminalUi
{
    internal const string Background = "#081820";
    internal const string Primary = "#F4FAFF";
    internal const string Muted = "#BDCED8";
    internal const string Accent = "#4EDAE9";
    internal const string Secondary = "#F47CB7";
    internal const string Success = "#7CE6A2";
    internal const string Warning = "#FFD479";
    internal const string Error = "#FF9B9B";
    private const string Divider = "#6B9AAD";
    private const int FooterRows = 3;
    private static int scrollHeight;
    private static int headerWidth;
    private static string screenTitle = "";
    internal static CancellationToken CancellationToken { private get; set; }
    internal static bool Interactive => AnsiConsole.Profile.Capabilities.Interactive
        && !Console.IsInputRedirected && !Console.IsOutputRedirected;
    internal static string MenuKeys => Key("↑ ↓", "Move") + "   " + Key("Enter", "Select") + "   " + Key("Esc", "Back");

    public static void Configure()
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            return;

        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        // Color is part of the interactive view. Leave the calling terminal's
        // environment alone and preserve plain output when it redirects stdout.
        var inheritedNoColor = Environment.GetEnvironmentVariable("NO_COLOR");
        try
        {
            Environment.SetEnvironmentVariable("NO_COLOR", null);
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = AnsiSupport.Yes,
                ColorSystem = ColorSystemSupport.TrueColor,
                Interactive = InteractionSupport.Yes
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("NO_COLOR", inheritedNoColor);
        }
    }

    public static void Begin(string title, string? description = null)
    {
        if (Interactive)
        {
            ResetScrollRegion();
            AnsiConsole.Clear();
            DrawFooter(MenuKeys, null);
        }
        screenTitle = title;
        WriteHeader();
        if (!string.IsNullOrWhiteSpace(description))
            AnsiConsole.MarkupLine($"[{Muted}]{Escape(description)}[/]");
        AnsiConsole.WriteLine();
    }

    public static void RunScreen(Action action) => AnsiConsole.AlternateScreen(() =>
    {
        try { action(); }
        finally { ResetScrollRegion(); }
    });

    public static T Choose<T>(
        IEnumerable<T> choices, Func<T, string> label, T cancelResult, Func<T, string?>? description = null,
        Func<int, IRenderable>? sidebar = null) where T : notnull
    {
        var items = choices.ToArray();
        if (items.Length == 0)
            return cancelResult;

        var selected = 0;
        var top = CurrentRow();
        var focus = Style.Parse($"bold {Background} on {Accent}");
        var normal = Style.Parse(Primary);
        return RunInteractionAsync(top, ReadSelectionAsync).GetAwaiter().GetResult();

        async Task<T> ReadSelectionAsync()
        {
            void Render()
            {
                var width = AnsiConsole.Profile.Width;
                var beside = sidebar is not null && width >= 72;
                var sidebarRows = sidebar is not null && !beside ? 8 : 0;
                var pageSize = Math.Clamp(AnsiConsole.Profile.Height - top - FooterRows - sidebarRows, 1, 12);
                var first = Math.Clamp(selected - pageSize / 2, 0, Math.Max(0, items.Length - pageSize));
                var list = new Rows(items.Skip(first).Take(pageSize).Select((item, row) =>
                {
                    var current = first + row == selected;
                    return new Text((current ? "› " : "  ") + Plain(label(item)), current ? focus : normal)
                    {
                        Overflow = Overflow.Ellipsis
                    };
                }));

                IRenderable body = list;
                if (sidebar is not null)
                {
                    var leftWidth = Math.Clamp(width / 3, 24, 42);
                    body = beside
                        ? new Table().NoBorder().HideHeaders().Expand()
                            .AddColumn(new TableColumn("").Width(leftWidth))
                            .AddColumn(new TableColumn("").Width(width - leftWidth - 5))
                            .AddRow(list, new Align(sidebar(width - leftWidth - 5), HorizontalAlignment.Right))
                        : new Rows(new Align(sidebar(width), HorizontalAlignment.Right), list);
                }

                DrawInteraction(top, body, MenuKeys, description?.Invoke(items[selected]));
            }

            Render();
            while (true)
            {
                var key = await ReadKeyAsync(Render, CancellationToken);
                if (key is null || key.Value.Key == ConsoleKey.Escape)
                    return cancelResult;
                if (key.Value.Key == ConsoleKey.Enter)
                    return items[selected];
                var next = key.Value.Key switch
                {
                    ConsoleKey.UpArrow => Math.Max(0, selected - 1),
                    ConsoleKey.DownArrow => Math.Min(items.Length - 1, selected + 1),
                    ConsoleKey.Home => 0,
                    ConsoleKey.End => items.Length - 1,
                    _ => selected
                };
                if (next == selected) continue;
                selected = next;
                Render();
            }
        }
    }

    internal static async Task<ConsoleKeyInfo?> ReadKeyAsync(Action resized, CancellationToken cancellationToken)
    {
        var size = (AnsiConsole.Profile.Width, AnsiConsole.Profile.Height);
        var input = AnsiConsole.Console.Input.ReadKeyAsync(intercept: true, cancellationToken);
        while (true)
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (await Task.WhenAny(input, Task.Delay(TimeSpan.FromMilliseconds(180), timer.Token)) == input)
            {
                await timer.CancelAsync();
                return await input;
            }
            cancellationToken.ThrowIfCancellationRequested();
            var current = (AnsiConsole.Profile.Width, AnsiConsole.Profile.Height);
            if (current == size) continue;
            size = current;
            resized();
        }
    }

    internal static string Key(string key, string label) => $"[bold {Accent}]{Escape(key)}[/] [{Muted}]{Escape(label)}[/]";

    internal static void DrawFooter(string keys, string? description)
    {
        var cursor = Console.GetCursorPosition();
        WriteFooter(keys, description);
        var column = Math.Clamp(cursor.Left, 0, Math.Max(0, Console.WindowWidth - 1));
        var row = Math.Clamp(cursor.Top - Console.WindowTop, 0, Math.Max(0, Console.WindowHeight - FooterRows - 1));
        Console.Write($"\u001b[{row + 1};{column + 1}H");
    }

    internal static async Task<T> RunInteractionAsync<T>(int top, Func<Task<T>> interaction)
    {
        Console.Write("\u001b[?25l");
        try { return await interaction(); }
        finally
        {
            ClearFrom(top);
            WriteFooter(MenuKeys, null);
            PositionBody(top);
            Console.Write("\u001b[?25h");
        }
    }

    internal static int CurrentRow() => Math.Max(1, Console.GetCursorPosition().Top - Console.WindowTop + 1);

    internal static void DrawInteraction(int top, IRenderable body, string keys, string? description)
    {
        SetScrollRegion(AnsiConsole.Profile.Height);
        if (headerWidth != AnsiConsole.Profile.Width)
        {
            Console.Write("\u001b[1;1H\u001b[2K");
            WriteHeader();
        }
        ClearFrom(top);
        AnsiConsole.Write(body);
        WriteFooter(keys, description);
        PositionBody(top);
    }

    private static void WriteHeader()
    {
        headerWidth = AnsiConsole.Profile.Width;
        var title = Clip(screenTitle, Math.Max(8, headerWidth - 33));
        AnsiConsole.Write(new Rule($"[bold {Accent}]›_ Portable Local Chat[/]  [{Muted}]│[/]  [bold {Primary}]{Escape(title)}[/]")
            .LeftJustified().RuleStyle(Style.Parse(Accent)));
    }

    private static void ClearFrom(int top)
    {
        PositionBody(top);
        Console.Write("\u001b[J");
    }

    private static void PositionBody(int top)
    {
        var bodyEnd = Math.Max(1, AnsiConsole.Profile.Height - FooterRows);
        Console.Write($"\u001b[{Math.Clamp(top, 1, bodyEnd)};1H");
    }

    private static void WriteFooter(string keys, string? description)
    {
        var height = AnsiConsole.Profile.Height;
        var width = Math.Max(1, AnsiConsole.Profile.Width - 1);
        if (!Interactive || height <= FooterRows + 2)
            return;

        SetScrollRegion(height);
        PositionFooter(height - 2);
        AnsiConsole.Markup($"[{Divider}]{new string('─', width)}[/]");
        PositionFooter(height - 1);
        if (new Segment(Markup.Remove(keys)).CellCount() <= width)
            AnsiConsole.Markup(keys);
        else
            AnsiConsole.Markup($"[{Muted}]{Escape(Clip(Markup.Remove(keys), width))}[/]");
        PositionFooter(height);
        if (!string.IsNullOrWhiteSpace(description))
            AnsiConsole.Markup($"[{Primary}]{Escape(Clip(description, width))}[/]");
    }

    private static void SetScrollRegion(int height)
    {
        if (height == scrollHeight || height <= FooterRows + 2) return;
        Console.Write($"\u001b[1;{height - FooterRows}r");
        scrollHeight = height;
    }

    private static void PositionFooter(int row) => Console.Write($"\u001b[{row};1H\u001b[2K");

    private static void ResetScrollRegion()
    {
        if (scrollHeight == 0) return;
        Console.Write("\u001b[r");
        scrollHeight = 0;
    }

    public static bool Confirm(string message)
    {
        DrawFooter(Key("Y", "Yes") + "   " + Key("N", "No") + "   " + Key("Enter", "Confirm"), null);
        return new ConfirmationPrompt(Escape(message)) { DefaultValue = false }
            .ShowAsync(AnsiConsole.Console, CancellationToken).GetAwaiter().GetResult();
    }

    public static void Notice(string message, bool error = false)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;
        AnsiConsole.MarkupLine($"[{(error ? Error : Success)}]{Escape(message)}[/]");
    }

    public static void Detail(string label, string? value)
    {
        AnsiConsole.MarkupLine($"[{Muted}]{Escape(label)}[/]  [{Primary}]{Escape(string.IsNullOrEmpty(value) ? "—" : value)}[/]");
    }

    public static void Section(IRenderable content, string? title = null)
    {
        AnsiConsole.Write(Frame(content, title));
        AnsiConsole.WriteLine();
    }

    internal static Panel Frame(IRenderable content, string? title = null)
    {
        var panel = new Panel(content).RoundedBorder().BorderStyle(Style.Parse(Accent));
        if (!string.IsNullOrEmpty(title))
            panel.Header($"[bold {Accent}]{Escape(title)}[/]");
        return panel;
    }

    public static string Escape(string value) => Markup.Escape(Plain(value));

    internal static string Plain(string value) =>
        new(value.Where(ch => !char.IsControl(ch) || ch is '\n' or '\t').ToArray());

    internal static string Clip(string value, int width)
    {
        var line = Plain(value).Replace('\n', ' ').Replace('\t', ' ');
        if (new Segment(line).CellCount() <= width)
            return line;
        var elements = StringInfo.GetTextElementEnumerator(line);
        var end = 0;
        var used = 0;
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            used += new Segment(element).CellCount();
            if (used >= width) break;
            end = elements.ElementIndex + element.Length;
        }
        return line[..end] + "…";
    }
}
