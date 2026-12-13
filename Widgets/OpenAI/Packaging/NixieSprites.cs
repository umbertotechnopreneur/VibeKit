using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Globalization;
using System.Resources;
using System.Runtime.InteropServices;
using OpenAIUsage.Windows;

// Compiled by Windows PowerShell. One compressed strip of native-size BGRA sprites per density.
public static class NixieSprites
{
    private const int Columns = 4;

    private sealed class Atlas
    {
        internal readonly byte[] Pixels;
        internal readonly int Width, Height;

        internal Atlas(string path)
        {
            using (var sheet = new Bitmap(path))
            {
                Width = sheet.Width;
                Height = sheet.Height;
                Pixels = ReadPixels(sheet);
            }
        }
    }

    public static void Build(string path, string output)
    {
        string folder = Path.GetDirectoryName(path);
        var amber = new Atlas(path);
        var first = new Atlas(Path.Combine(folder, "nixie-blue-ap.png"));
        var last = new Atlas(Path.Combine(folder, "nixie-blue-qz.png"));
        var numbers = new Atlas(Path.Combine(folder, "nixie-blue-numbers.png"));
        using (var buffer = new MemoryStream())
        {
            using (var resources = new ResourceWriter(buffer))
            {
                foreach (int scale in NixieLayout.Densities())
                {
                    int width = NixieLayout.CellWidth(scale);
                    int height = NixieLayout.Height(scale);
                    using (var strip = new MemoryStream())
                    {
                        using (var packed = new DeflateStream(strip, CompressionMode.Compress, true))
                        {
                            foreach (char c in NixieLayout.Blue)
                            {
                                // Optical centers and half-heights, measured in the 256x384 source cells.
                                if (c >= 'A' && c <= 'P') RenderBlue(packed, first, c - 'A', width, height, 202, 80, false);
                                else if (c >= 'Q' && c <= 'Z') RenderBlue(packed, last, c - 'Q', width, height, 197, 80, false);
                                else if (c == ' ') RenderBlue(packed, last, 10, width, height, 197, 80, true);
                                else RenderBlue(packed, numbers, "0123456789-.".IndexOf(c), width, height, 195, 88, false);
                            }
                            for (int i = 0; i < NixieLayout.Amber.Length; i++)
                                RenderAmber(packed, amber, i, NixieLayout.PriceWidth(scale), height);
                        }
                        resources.AddResource(scale.ToString(CultureInfo.InvariantCulture), strip.ToArray());
                    }
                }
            }
            File.WriteAllBytes(output, buffer.ToArray());
        }
    }

    private static byte[] ReadPixels(Bitmap sheet)
    {
        var bounds = new Rectangle(0, 0, sheet.Width, sheet.Height);
        var data = sheet.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var pixels = new byte[sheet.Width * sheet.Height * 4];
            for (int y = 0; y < sheet.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * sheet.Width * 4, sheet.Width * 4);
            return pixels;
        }
        finally { sheet.UnlockBits(data); }
    }

    private static void RenderAmber(Stream output, Atlas sheet, int index, int width, int height)
    {
        byte[] pixels = sheet.Pixels;
        double cellWidth = (double)sheet.Width / Columns, cellHeight = (double)sheet.Height / Columns;
        double step = cellHeight / height;
        double left = (index % Columns + .5) * cellWidth - width * step / 2;
        // The glass is slightly below the center of each square in the source artwork.
        double top = (index / Columns + .028) * cellHeight;
        int end = (int)((index / Columns + 1) * cellHeight);
        var tile = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            double x0 = left + x * step, y0 = top + y * step;
            double x1 = x0 + step, y1 = Math.Min(end, y0 + step);
            double alpha = 0, r = 0, g = 0, b = 0, emission = 0, halo = 0;
            // Integrate the wire separately so dark mesh crossing it doesn't dim the hot center.
            for (int sy = (int)y0; sy < y1; sy++)
            for (int sx = (int)x0; sx < x1; sx++)
            {
                int p = (sy * sheet.Width + sx) * 4;
                double weight = (Math.Min(sx + 1, x1) - Math.Max(sx, x0))
                              * (Math.Min(sy + 1, y1) - Math.Max(sy, y0)) * pixels[p + 3] / 255.0;
                double red = pixels[p + 2], green = pixels[p + 1], blue = pixels[p];
                alpha += weight;
                r += red * weight;
                g += green * weight;
                b += blue * weight;
                // Exclude white reflections on the glass. Only saturated orange light blooms.
                double light = Unit((red - 180) / 75) * Unit((red - blue - 90) / 100);
                halo += light * weight;
                emission += light * Unit((green - 72) / 115) * weight;
            }
            if (alpha == 0) continue;
            double core = Unit((emission / alpha - .06) / .57);
            core = core * core * (3 - 2 * core);
            double glow = halo / alpha;
            Store(tile, (y * width + x) * 4, alpha / (step * step),
                .83 * r / alpha + 87 * glow,
                .86 * g / alpha + 28 * glow + 88 * core,
                .88 * b / alpha + 185 * core * core);
        }
        output.Write(tile, 0, tile.Length);
    }

    // Keep the glass caps, but give the wire the same cap height across the three sheets.
    private static double GlassY(double t, double wire)
    {
        if (t < .18) return -166 + (166 - wire) * t / .18;
        if (t > .82) return wire + (166 - wire) * (t - .82) / .18;
        return (t - .5) * wire / .32;
    }

    private static void RenderBlue(Stream output, Atlas sheet, int index, int width, int height,
        double center, double wire, bool off)
    {
        var tile = new byte[width * height * 4];
        double unitX = sheet.Width / (Columns * 256.0), unitY = sheet.Height / (Columns * 384.0);
        double left = (index % Columns * 256 + 39) * unitX;
        double middle = (index / Columns * 384 + center) * unitY;
        double step = 178 * unitX / width;
        for (int y = 0; y < height; y++)
        {
            double y0 = middle + GlassY((double)y / height, wire) * unitY;
            double y1 = middle + GlassY((double)(y + 1) / height, wire) * unitY;
            for (int x = 0; x < width; x++)
            {
                double x0 = left + x * step, x1 = x0 + step;
                double a = 0, r = 0, g = 0, b = 0;
                for (int sy = (int)y0; sy < y1; sy++)
                for (int sx = (int)x0; sx < x1; sx++)
                {
                    int p = (sy * sheet.Width + sx) * 4;
                    double weight = (Math.Min(sx + 1, x1) - Math.Max(sx, x0))
                                  * (Math.Min(sy + 1, y1) - Math.Max(sy, y0)) * sheet.Pixels[p + 3] / 255.0;
                    a += weight;
                    r += weight * sheet.Pixels[p + 2];
                    g += weight * sheet.Pixels[p + 1];
                    b += weight * sheet.Pixels[p];
                }
                if (a == 0) continue;
                // Feather the outside of the curved glass, leaving the mesh and highlights intact.
                double dx = Math.Max(0, Math.Abs((x + .5) / width - .5) * 178 - 25);
                double dy = Math.Max(0, Math.Abs((y + .5) / height - .5) * 332 - 102);
                double mask = Unit((59 - Math.Sqrt(dx * dx + dy * dy)) / 9);
                double gain = off ? .64 : 1;
                double light = off ? 0 : Unit((b - r) / (135 * a));
                Store(tile, (y * width + x) * 4, mask * a / (step * (y1 - y0)),
                    r / a * gain + light * 24, g / a * gain + light * 32, b / a * gain + light * 48);
            }
        }
        output.Write(tile, 0, tile.Length);
    }

    // WriteableBitmap expects premultiplied BGRA.
    private static void Store(byte[] tile, int offset, double alpha, double r, double g, double b)
    {
        tile[offset] = Channel(Unit(b / 255) * alpha);
        tile[offset + 1] = Channel(Unit(g / 255) * alpha);
        tile[offset + 2] = Channel(Unit(r / 255) * alpha);
        tile[offset + 3] = Channel(alpha);
    }

    private static double Unit(double value) { return Math.Max(0, Math.Min(1, value)); }
    private static byte Channel(double value) { return (byte)Math.Round(Unit(value) * 255); }
}
