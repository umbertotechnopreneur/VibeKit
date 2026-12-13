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
        var amber = new Atlas(path);
        using (var buffer = new MemoryStream())
        {
            using (var resources = new ResourceWriter(buffer))
            {
                foreach (int scale in NixieLayout.Densities())
                {
                    int height = NixieLayout.Height(scale);
                    using (var strip = new MemoryStream())
                    {
                        using (var packed = new DeflateStream(strip, CompressionMode.Compress, true))
                        {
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
            if (NixieLayout.Amber[index] == ' ')
            {
                // Retain the mesh and glass highlights without the warm backlight.
                double glass = (.22 * r + .52 * g + .26 * b) / alpha;
                Store(tile, (y * width + x) * 4, .78 * alpha / (step * step),
                    glass * .78, glass * .72, glass * .68);
                continue;
            }
            Store(tile, (y * width + x) * 4, alpha / (step * step),
                .83 * r / alpha + 87 * glow,
                .86 * g / alpha + 28 * glow + 88 * core,
                .88 * b / alpha + 185 * core * core);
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
