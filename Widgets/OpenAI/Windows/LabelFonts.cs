using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;

namespace OpenAIUsage.Windows;

[Bindable]
public sealed class LabelFontChoice(string? name)
{
    public string? Name { get; } = name;
    public string DisplayName => Name ?? "System default";
    public FontFamily Typeface => Name is null ? FontFamily.XamlAutoFontFamily : new FontFamily(Name);
    public override string ToString() => DisplayName;
}

internal static class LabelFonts
{
    // Defer enumeration until a custom font is used or Settings opens.
    private static readonly Lazy<string[]> Families = new(ReadFamilies);
    internal static IEnumerable<string> Installed => Families.Value;

    internal static string? Resolve(string? requested) =>
        string.IsNullOrWhiteSpace(requested) ? null : Installed.FirstOrDefault(
            family => string.Equals(family, requested, StringComparison.OrdinalIgnoreCase));

    private static string[] ReadFamilies()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        nint dc = GetDC(0);
        if (dc == 0) return [];
        try
        {
            const byte defaultCharset = 1, symbolCharset = 2;
            var filter = new LogFont { Charset = defaultCharset, FaceName = "" };
            EnumFontFamiliesExW(dc, ref filter, AddFamily, 0, 0);
            int AddFamily(in LogFont font, nint metrics, uint type, nint data)
            {
                // GDI also returns vertical aliases and symbol-only faces.
                if (font.Charset != symbolCharset && font.FaceName.Length > 0 && font.FaceName[0] != '@')
                    names.Add(font.FaceName);
                return 1;
            }
        }
        finally { ReleaseDC(0, dc); }
        return names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, Charset, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string FaceName;
    }

    private delegate int FontCallback(in LogFont font, nint metrics, uint type, nint data);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint window);
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int EnumFontFamiliesExW(nint dc, ref LogFont filter, FontCallback callback, nint data, uint flags);
}
