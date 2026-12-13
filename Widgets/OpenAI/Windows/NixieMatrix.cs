using System.Globalization;
using System.IO.Compression;
using System.Resources;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace OpenAIUsage.Windows;

// Each row is one native-resolution bitmap. Spaces, including those under the
// ivory captions, are real unlit glass. The wider amber readouts occupy 3 or 6 cells.
internal sealed class NixieMatrix
{
    internal const int Columns = 39;
    internal const int PriceColumn = 16;
    internal const int SecondPriceColumn = 27;
    private static readonly ResourceManager Sprites = new("OpenAIUsage.Windows.Nixie", typeof(NixieMatrix).Assembly);
    private readonly double scale;
    private readonly int cell, priceWidth, height, stride;
    private readonly byte[]? sprites;
    private readonly byte[] line;
    private readonly FontFamily font;
    private readonly SolidColorBrush ivory = new(Microsoft.UI.ColorHelper.FromArgb(255, 255, 232, 199));
    private readonly double fontScale;

    internal static int Density(double scale) => NixieLayout.Densities().MinBy(d => Math.Abs(d - 100 * scale));
    internal static int WidthPixels(int density) => Columns * NixieLayout.CellWidth(density);
    internal static int RowPixels(int density) => NixieLayout.Height(density) + (int)Math.Round(4 * density / 100.0);

    internal NixieMatrix(double scale, FontFamily font)
    {
        this.scale = scale;
        this.font = font;
        int density = Density(scale);
        cell = NixieLayout.CellWidth(density);
        priceWidth = NixieLayout.PriceWidth(density);
        height = NixieLayout.Height(density);
        stride = WidthPixels(density) * 4;
        line = new byte[stride * height];
        RowHeight = RowPixels(density) / scale;
        fontScale = density / (100 * scale);
        try
        {
            string key = density.ToString(CultureInfo.InvariantCulture);
            if (Sprites.GetObject(key, CultureInfo.InvariantCulture) is not byte[] compressed)
                throw new MissingManifestResourceException($"Missing Nixie density {key}.");
            using var source = new MemoryStream(compressed, writable: false);
            using var decoder = new DeflateStream(source, CompressionMode.Decompress);
            var pixels = new byte[4 * height * (NixieLayout.Blue.Length * cell + NixieLayout.Amber.Length * priceWidth)];
            decoder.ReadExactly(pixels);
            sprites = pixels;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or MissingManifestResourceException)
        {
            Diagnostics.Record("costs.nixie.failed", error.GetType().Name);
        }
    }

    private double RowHeight { get; }

    internal Grid Row(string name, string blue, string? price = null, string? second = null)
    {
        var row = new Grid { Width = Columns * cell / scale, Height = RowHeight, UseLayoutRounding = true };
        AutomationProperties.SetName(row, name);
        AutomationProperties.SetAccessibilityView(row, AccessibilityView.Content);
        blue = blue.ToUpperInvariant();
        if (sprites is null || blue.Any(c => !NixieLayout.Blue.Contains(c)))
        {
            Caption(row, blue, 1, price is null ? 21 : PriceColumn - 1, 17, TextAlignment.Left);
            if (price is not null) Caption(row, price, PriceColumn, PriceCells(price), 21);
            if (second is not null) Caption(row, second, SecondPriceColumn, PriceCells(second), 21);
            return row;
        }

        Array.Clear(line);
        for (int column = 0; column < Columns;)
        {
            string? number = column == PriceColumn ? price : column == SecondPriceColumn ? second : null;
            if (number is not null)
            {
                int span = PriceCells(number);
                int x = column * cell + (span * cell - number.Length * priceWidth) / 2;
                foreach (char c in number)
                {
                    int offset = NixieLayout.Blue.Length * cell + NixieLayout.Amber.IndexOf(c) * priceWidth;
                    Blit(offset, x, priceWidth);
                    x += priceWidth;
                }
                column += span;
                continue;
            }
            char glyph = column > 0 && column <= blue.Length ? blue[column - 1] : ' ';
            Blit(NixieLayout.Blue.IndexOf(glyph) * cell, column * cell, cell);
            column++;
        }
        var bitmap = new WriteableBitmap(Columns * cell, height);
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(line);
        bitmap.Invalidate();
        var tubes = new Image
        {
            Source = bitmap, Width = row.Width, Height = height / scale,
            VerticalAlignment = VerticalAlignment.Center, UseLayoutRounding = true, IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(tubes, AccessibilityView.Raw);
        row.Children.Add(tubes);
        return row;
    }

    private void Blit(int offset, int x, int width)
    {
        int src = offset * height * 4;
        for (int y = 0; y < height; y++)
            Buffer.BlockCopy(sprites!, src + y * width * 4, line, y * stride + x * 4, width * 4);
    }

    internal static int PriceCells(string text) => (text.Length * 3 + 1) / 2;

    internal void Caption(Grid row, string text, int start, int count, double size = 18,
        TextAlignment alignment = TextAlignment.Center)
    {
        var caption = new TextBlock
        {
            Text = text, FontFamily = font, FontSize = size * fontScale, Foreground = ivory,
            TextAlignment = alignment, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap,
            Width = count * cell / scale, Margin = new(start * cell / scale, 0, 0, 0)
        };
        AutomationProperties.SetAccessibilityView(caption, AccessibilityView.Raw);
        row.Children.Add(caption);
    }
}
