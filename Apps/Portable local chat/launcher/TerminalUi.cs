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
    private const int ScreenInset = 1;
    private static (int Top, int Bottom) scrollRegion;
    private static int headerWidth;
    private static int headerRow;
    private static string screenTitle = "";
    private static string? screenDescription;
    internal static CancellationToken CancellationToken { private get; set; }
    internal static bool Interactive => AnsiConsole.Profile.Capabilities.Interactive
        && !Console.IsInputRedirected && !Console.IsOutputRedirected;
    internal static string MenuKeys => Key("↑ ↓", "Move") + "   " + Key("Enter", "Select") + "   " + Key("Esc", "Back");
    private static int HorizontalInset => Interactive && AnsiConsole.Profile.Width >= 4 ? ScreenInset : 0;
    internal static int ContentWidth => Math.Max(1, AnsiConsole.Profile.Width - 2 * HorizontalInset);
    internal static int ContentRowsFrom(int row) => Math.Max(1, BodyEnd(AnsiConsole.Profile.Height) - row + 1);
    private static int HeaderRow(int height) => height >= 10 ? 1 + ScreenInset : 1;
    private static int FooterEnd(int height) => height >= 10 ? height - ScreenInset : height;
    private static int BodyEnd(int height) => height >= 6 ? FooterEnd(height) - FooterRows : height;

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
        screenDescription = description;
        WriteHeader();
        AnsiConsole.WriteLine();
    }

    public static void RunScreen(Action action) => AnsiConsole.AlternateScreen(() =>
    {
        try { action(); }
        finally { ResetScrollRegion(); }
    });

    public static T Choose<T>(
        IEnumerable<T> choices, Func<T, string> label, T cancelResult, Func<T, string?>? description = null,
        Func<int, IRenderable>? sidebar = null, T? initial = default, Func<T, int, bool>? adjust = null,
        Func<T, int, int, IRenderable>? selectedSidebar = null, bool keepBody = false) where T : notnull
    {
        var items = choices.ToArray();
        if (items.Length == 0)
            return cancelResult;

        var selected = initial is null ? 0 : Math.Max(0, Array.IndexOf(items, initial));
        var top = CurrentRow();
        var focus = Style.Parse($"bold {Background} on {Accent}");
        var normal = Style.Parse(Primary);
        var keys = adjust is null ? MenuKeys : Key("↑ ↓", "Move") + "   " + Key("← →", "Change") +
            "   " + Key("Enter", "Select") + "   " + Key("Esc", "Back");
        return RunInteractionAsync(top, ReadSelectionAsync, clearOnExit: !keepBody).GetAwaiter().GetResult();

        async Task<T> ReadSelectionAsync()
        {
            void Render()
            {
                var width = ContentWidth;
                var room = ContentRowsFrom(top);
                bool hasDetails = sidebar is not null || selectedSidebar is not null;
                var beside = hasDetails && width >= 72 && room >= 5;
                var stacked = hasDetails && !beside && room >= (selectedSidebar is null ? 11 : 8);
                int stackedRows = stacked ? Math.Min(selectedSidebar is null ? 8 : 6, room - 4) : 0;
                var pageSize = Math.Clamp(room - stackedRows - 1, 1, 12);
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
                if (beside || stacked)
                {
                    var leftWidth = Math.Clamp(width / 3, 24, 42);
                    var detailWidth = beside ? width - leftWidth - 5 : width;
                    var details = selectedSidebar is not null
                        ? selectedSidebar(items[selected], detailWidth, beside ? room - 1 : stackedRows)
                        : sidebar!(detailWidth);
                    body = beside
                        ? new Table().NoBorder().HideHeaders().Expand()
                            .AddColumn(new TableColumn("").Width(leftWidth))
                            .AddColumn(new TableColumn("").Width(detailWidth))
                            .AddRow(list, new Align(details, HorizontalAlignment.Right))
                        : new Rows(new Align(details, HorizontalAlignment.Right), list);
                }

                var detail = description?.Invoke(items[selected]);
                if (items.Length > pageSize)
                {
                    var range = $"{first + 1}–{Math.Min(items.Length, first + pageSize)} of {items.Length}";
                    detail = string.IsNullOrEmpty(detail) ? range : $"{range} · {detail}";
                }
                DrawInteraction(top, body, keys, detail);
            }

            Render();
            while (true)
            {
                var key = await ReadKeyAsync(Render, CancellationToken);
                if (key is null || key.Value.Key == ConsoleKey.Escape)
                    return cancelResult;
                if (key.Value.Key == ConsoleKey.Enter)
                    return items[selected];
                if (adjust is not null && key.Value.Key is ConsoleKey.LeftArrow or ConsoleKey.RightArrow)
                {
                    if (adjust(items[selected], key.Value.Key == ConsoleKey.LeftArrow ? -1 : 1))
                        Render();
                    continue;
                }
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
        var row = Math.Clamp(cursor.Top - Console.WindowTop, 0, BodyEnd(AnsiConsole.Profile.Height) - 1);
        Console.Write($"\u001b[{row + 1};{column + 1}H");
    }

    internal static async Task<T> RunInteractionAsync<T>(int top, Func<Task<T>> interaction, bool clearOnExit = true)
    {
        Console.Write("\u001b[?25l");
        try { return await interaction(); }
        finally
        {
            if (clearOnExit) ClearFrom(top);
            WriteFooter(MenuKeys, null);
            PositionBody(top);
            Console.Write("\u001b[?25h");
        }
    }

    internal static int CurrentRow() => Math.Max(1, Console.GetCursorPosition().Top - Console.WindowTop + 1);

    internal static void DrawInteraction(int top, IRenderable body, string keys, string? description)
    {
        SetScrollRegion(AnsiConsole.Profile.Height);
        if (headerWidth != ContentWidth || headerRow != HeaderRow(AnsiConsole.Profile.Height))
        {
            Console.Write($"\u001b[{headerRow};1H\u001b[2K");
            WriteHeader();
        }
        ClearFrom(top);
        Write(body);
        WriteFooter(keys, description);
        PositionBody(top);
    }

    private static void WriteHeader()
    {
        headerWidth = ContentWidth;
        headerRow = HeaderRow(AnsiConsole.Profile.Height);
        if (Interactive) Console.Write($"\u001b[{headerRow};1H\u001b[2K");
        if (headerWidth >= 30)
        {
            var title = Clip(screenTitle, Math.Max(1, headerWidth - 31));
            Write(new Rule($"[bold {Accent}]›_ Portable Local Chat[/]  [{Muted}]│[/]  [bold {Primary}]{Escape(title)}[/]")
                .LeftJustified().RuleStyle(Style.Parse(Accent)));
        }
        else
            WriteMarkupLine($"[bold {Accent}]{Escape(Clip(screenTitle, headerWidth))}[/]");
        if (!string.IsNullOrWhiteSpace(screenDescription))
        {
            if (Interactive) Console.Write($"\u001b[{headerRow + 1};1H\u001b[2K");
            WriteMarkupLine($"[{Muted}]{Escape(Clip(screenDescription, headerWidth))}[/]");
        }
    }

    private static void ClearFrom(int top)
    {
        PositionBody(top);
        Console.Write("\u001b[J");
    }

    private static void PositionBody(int top)
    {
        var bodyEnd = BodyEnd(AnsiConsole.Profile.Height);
        Console.Write($"\u001b[{Math.Clamp(top, 1, bodyEnd)};1H");
    }

    private static void WriteFooter(string keys, string? description)
    {
        var height = AnsiConsole.Profile.Height;
        var width = ContentWidth;
        if (!Interactive || height <= FooterRows + 2)
            return;

        SetScrollRegion(height);
        var end = FooterEnd(height);
        PositionFooter(end - 2);
        AnsiConsole.Markup($"[{Divider}]{new string('─', width)}[/]");
        PositionFooter(end - 1);
        if (new Segment(Markup.Remove(keys)).CellCount() <= width)
            AnsiConsole.Markup(keys);
        else
            AnsiConsole.Markup($"[{Muted}]{Escape(Clip(Markup.Remove(keys), width))}[/]");
        PositionFooter(end);
        if (!string.IsNullOrWhiteSpace(description))
            AnsiConsole.Markup($"[{Primary}]{Escape(Clip(description, width))}[/]");
    }

    private static void SetScrollRegion(int height)
    {
        if (height <= FooterRows + 2)
        {
            ResetScrollRegion();
            return;
        }
        var region = (Top: HeaderRow(height), Bottom: BodyEnd(height));
        if (scrollRegion == region) return;
        Console.Write($"\u001b[{region.Top};{region.Bottom}r");
        scrollRegion = region;
    }

    private static void PositionFooter(int row) =>
        Console.Write($"\u001b[{row};1H\u001b[2K\u001b[{row};{1 + HorizontalInset}H");

    private static void ResetScrollRegion()
    {
        if (scrollRegion == default) return;
        Console.Write("\u001b[r");
        scrollRegion = default;
    }

    public static bool Confirm(string message)
    {
        DrawFooter(Key("Y", "Yes") + "   " + Key("N", "No") + "   " + Key("Enter", "Confirm"), null);
        return new ConfirmationPrompt(PromptLabel(message)) { DefaultValue = false }
            .ShowAsync(AnsiConsole.Console, CancellationToken).GetAwaiter().GetResult();
    }

    internal static bool ConfirmInline(string message)
    {
        if (AnsiConsole.Profile.Height <= FooterRows + 2)
            return Confirm(message);

        try { return DecideAsync().GetAwaiter().GetResult(); }
        finally { DrawFooter(MenuKeys, null); }

        async Task<bool> DecideAsync()
        {
            void Draw() => DrawFooter(Key("Y", "Confirm") + "   " + Key("N / Esc", "Cancel"), message);
            Draw();
            while (true)
            {
                var key = await ReadKeyAsync(Draw, CancellationToken);
                if (key is null || key.Value.Key is ConsoleKey.N or ConsoleKey.Escape)
                    return false;
                if (key.Value.Key == ConsoleKey.Y &&
                    (key.Value.Modifiers & (ConsoleModifiers.Control | ConsoleModifiers.Alt)) == 0)
                    return true;
            }
        }
    }

    public static void Notice(string message, bool error = false)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;
        WriteMarkupLine($"[{(error ? Error : Success)}]{Escape(message)}[/]");
    }

    public static void Detail(string label, string? value)
    {
        WriteMarkupLine($"[{Muted}]{Escape(label)}[/]  [{Primary}]{Escape(string.IsNullOrEmpty(value) ? "—" : value)}[/]");
    }

    public static void Section(IRenderable content, string? title = null)
    {
        Write(Frame(content, title));
        AnsiConsole.WriteLine();
    }

    internal static void Write(IRenderable content) =>
        AnsiConsole.Write(HorizontalInset == 0 ? content :
            new Padder(content, new Padding(HorizontalInset, 0, HorizontalInset, 0)));

    internal static void WriteMarkupLine(string markup) => Write(new Markup(markup + Environment.NewLine));

    internal static string PromptLabel(string label) => new string(' ', HorizontalInset) + Escape(label);
    internal static string ProgressLabel(string label) => PromptLabel(label);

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
