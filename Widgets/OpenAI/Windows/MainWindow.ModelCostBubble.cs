using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using global::Windows.Foundation;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    // Shape the native window and draw the copper rim from the same contour.
    private sealed class ModelCostBubble
    {
        internal const double PointerHeight = 17;
        private const double PointerHalfWidth = 18;
        private const double Radius = 14;
        private const int ArcSteps = 10;
        private readonly Polygon halo = new()
        {
            Stroke = new SolidColorBrush(ColorHelper.FromArgb(36, 255, 110, 25)),
            Stretch = Stretch.None, StrokeThickness = 10, StrokeLineJoin = PenLineJoin.Round
        };
        private readonly Polygon glow = new()
        {
            Stroke = new SolidColorBrush(ColorHelper.FromArgb(148, 255, 101, 14)),
            Stretch = Stretch.None, StrokeThickness = 4, StrokeLineJoin = PenLineJoin.Round
        };
        private readonly Polygon rim = new()
        {
            Stretch = Stretch.None, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round,
            Stroke = new LinearGradientBrush
            {
                StartPoint = new(0, 0), EndPoint = new(0, 1),
                GradientStops =
                {
                    new() { Color = Rgb(0xFFF0CF), Offset = 0 },
                    new() { Color = Rgb(0xFFA455), Offset = .14 },
                    new() { Color = Rgb(0xED8036), Offset = .66 },
                    new() { Color = Rgb(0xFFDB99), Offset = 1 }
                }
            }
        };

        private (int Width, int Height, int Tip, double Scale, bool Below)? outline;
        internal Grid Root { get; }
        internal Grid Body { get; }

        internal ModelCostBubble(Grid body)
        {
            Body = body;
            var chrome = new Canvas { IsHitTestVisible = false, Children = { halo, glow, rim } };
            // Opaque smoked glass keeps the contrast independent of the desktop wallpaper.
            Root = new Grid
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new(0, 0), EndPoint = new(1, 0),
                    GradientStops =
                    {
                        new() { Color = Rgb(0x070B12), Offset = 0 },
                        new() { Color = Rgb(0x02101F), Offset = .20 },
                        new() { Color = Rgb(0x040912), Offset = .40 },
                        new() { Color = Rgb(0x100C0B), Offset = .45 },
                        new() { Color = Rgb(0x030811), Offset = .60 },
                        new() { Color = Rgb(0x08090C), Offset = 1 }
                    }
                },
                Children = { body, chrome }
            };
        }

        internal static void RemoveSystemFrame(nint hwnd)
        {
            // The client area must reach the entire region, including the pointer.
            const int style = -16, extendedStyle = -20;
            const int caption = 0x00C00000, thickFrame = 0x00040000;
            const int windowEdge = 0x100, clientEdge = 0x200, staticEdge = 0x20000, modalFrame = 0x1;
            bool changed = RemoveStyle(style, caption | thickFrame);
            changed |= RemoveStyle(extendedStyle, windowEdge | clientEdge | staticEdge | modalFrame);
            if (changed)
            {
                const uint frameChanged = 0x0020, keepPositionSizeOrderAndFocus = 0x0002 | 0x0001 | 0x0004 | 0x0010;
                SetWindowPos(hwnd, 0, 0, 0, 0, 0, frameChanged | keepPositionSizeOrderAndFocus);
            }

            const uint borderColor = 34, cornerPreference = 33;
            uint borderNone = 0xFFFFFFFE, doNotRound = 1;
            DwmSetWindowAttribute(hwnd, borderColor, ref borderNone, sizeof(uint));
            DwmSetWindowAttribute(hwnd, cornerPreference, ref doNotRound, sizeof(uint));

            bool RemoveStyle(int index, int mask)
            {
                nint current = GetWindowLongPtr(hwnd, index);
                if ((current & mask) == 0) return false;
                SetWindowLongPtr(hwnd, index, current & ~mask);
                return true;
            }
        }

        internal void Place(nint hwnd, int width, int height, int anchor, double scale, bool below, bool force)
        {
            int clearance = Math.Min(width / 2, (int)Math.Ceiling((Radius + PointerHalfWidth + 2) * scale));
            int tip = Math.Clamp(anchor, clearance, width - clearance);
            var next = (width, height, tip, scale, below);
            if (!force && outline == next) return;

            double w = width / scale, h = height / scale;
            Body.Margin = below ? new(2, PointerHeight + 2, 2, 2) : new(2, 2, 2, PointerHeight + 2);
            // Inset the strokes to keep them inside the region's pixel boundary.
            rim.Points = Contour(w, h, tip / scale, below, 1.4);
            glow.Points = Contour(w, h, tip / scale, below, 2);
            halo.Points = Contour(w, h, tip / scale, below, 5);
            var points = Contour(w, h, tip / scale, below);
            var pixels = new ScreenPoint[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                pixels[i].X = (int)Math.Round(points[i].X * scale);
                pixels[i].Y = (int)Math.Round(points[i].Y * scale);
            }

            const int winding = 2;
            nint region = CreatePolygonRgn(pixels, pixels.Length, winding);
            if (region == 0 || SetWindowRgn(hwnd, region, true) == 0)
            {
                if (region != 0) DeleteObject(region);
                Diagnostics.Record("costs.shape.failed", "Could not apply the popup outline.");
                return;
            }
            // Windows now owns the region.
            outline = next;
        }

        private static PointCollection Contour(double width, double height, double tip, bool below, double inset = 0)
        {
            var points = new PointCollection();
            double top = PointerHeight + inset;
            double radius = Radius - inset;
            double halfBase = PointerHalfWidth - inset * .4;
            Add(tip - halfBase, top);
            Add(tip, inset * 1.4);
            Add(tip + halfBase, top);
            Arc(width - Radius, PointerHeight + Radius, -1);
            Arc(width - Radius, height - Radius, 0);
            Arc(Radius, height - Radius, 1);
            Arc(Radius, PointerHeight + Radius, 2);
            return points;

            void Add(double x, double y) => points.Add(new Point(x, below ? y : height - y));
            void Arc(double x, double y, int quadrant)
            {
                for (int i = 0; i <= ArcSteps; i++)
                {
                    double angle = (quadrant + i / (double)ArcSteps) * Math.PI / 2;
                    Add(x + radius * Math.Cos(angle), y + radius * Math.Sin(angle));
                }
            }
        }
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreatePolygonRgn([In] ScreenPoint[] points, int count, int fillMode);
}
