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

// One sprite strip per display size. Equal readings share a bitmap, never a XAML element.
internal sealed class NixieReadouts
{
    private static readonly ResourceManager Sprites = new("OpenAIUsage.Windows.Nixie", typeof(NixieReadouts).Assembly);
    private readonly Dictionary<string, WriteableBitmap> readings = new();
    private readonly byte[]? sprites;
    private readonly int cell, height;
    private readonly double scale;

    internal NixieReadouts(double scale, double logicalHeight)
    {
        this.scale = scale;
        int density = NixieLayout.Densities().MinBy(d => Math.Abs(NixieLayout.Height(d) - logicalHeight * scale));
        cell = NixieLayout.PriceWidth(density);
        height = NixieLayout.Height(density);
        try
        {
            string key = density.ToString(CultureInfo.InvariantCulture);
            if (Sprites.GetObject(key, CultureInfo.InvariantCulture) is not byte[] compressed)
                throw new MissingManifestResourceException($"Missing Nixie density {key}.");
            using var source = new MemoryStream(compressed, writable: false);
            using var decoder = new DeflateStream(source, CompressionMode.Decompress);
            var pixels = new byte[4 * cell * height * NixieLayout.Amber.Length];
            decoder.ReadExactly(pixels);
            sprites = pixels;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or MissingManifestResourceException)
        {
            Diagnostics.Record("costs.nixie.failed", error.GetType().Name);
        }
    }

    internal double Width(int slots) => slots * cell / scale;

    // Give lit digits individual opacity targets. Keep the empty tube bank as one bitmap.
    internal FrameworkElement Price(string price, Brush foreground, List<Image> litDigits, int slots = 0)
    {
        if (sprites is null || price.Length == 0 || price.Any(c => !NixieLayout.Amber.Contains(c)))
            return Display(price, foreground, slots);

        var bank = new StackPanel { Orientation = Orientation.Horizontal, IsHitTestVisible = false };
        if (slots > price.Length) bank.Children.Add(Display("", foreground, slots - price.Length));
        foreach (char glyph in price)
        {
            var tube = Display(glyph.ToString(), foreground);
            bank.Children.Add(tube);
            if (char.IsAsciiDigit(glyph) && tube is Image image) litDigits.Add(image);
        }
        return bank;
    }

    internal FrameworkElement Display(string price, Brush foreground, int slots = 0)
    {
        // Right alignment keeps every × in the same column. A space lights no digit.
        string text = price.PadLeft(slots);
        FrameworkElement display;
        if (sprites is null || text.Any(c => !NixieLayout.Amber.Contains(c)))
        {
            display = new TextBlock
            {
                Text = price, Foreground = foreground, FontSize = height / scale * .64,
                TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
        }
        else
        {
            if (!readings.TryGetValue(text, out var bitmap))
            {
                bitmap = Compose(text);
                readings.Add(text, bitmap);
            }
            display = new Image { Source = bitmap, Height = height / scale, UseLayoutRounding = true };
        }
        display.Width = Width(text.Length);
        display.IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(display, AccessibilityView.Raw);
        return display;
    }

    private WriteableBitmap Compose(string text)
    {
        int width = text.Length * cell;
        var pixels = new byte[width * height * 4];
        for (int column = 0; column < text.Length; column++)
        {
            int offset = NixieLayout.Amber.IndexOf(text[column]) * cell * height;
            for (int y = 0; y < height; y++)
                Buffer.BlockCopy(sprites!, (offset + y * cell) * 4, pixels, (y * width + column * cell) * 4, cell * 4);
        }
        var bitmap = new WriteableBitmap(width, height);
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels);
        bitmap.Invalidate();
        return bitmap;
    }
}
