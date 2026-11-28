using System.Runtime.InteropServices;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private (string Edge, int Width, int Height, int Diameter)? dockShape;

    private void ApplyDockWindowShape(int width, int height)
    {
        if (dockedEdge is null || width <= 0 || height <= 0) return;
        int diameter = Math.Clamp((int)Math.Round(24 * root.XamlRoot.RasterizationScale), 1, Math.Min(width, height));
        var shape = (dockedEdge, width, height, diameter);
        if (dockShape == shape) return;
        nint rounded = CreateRoundRectRgn(0, 0, width + 1, height + 1, diameter, diameter);
        if (rounded == 0) return;
        nint square = dockedEdge switch
        {
            "top" => CreateRectRgn(0, 0, width, height / 2 + 1),
            "bottom" => CreateRectRgn(0, height / 2, width, height),
            "left" => CreateRectRgn(0, 0, width / 2 + 1, height),
            _ => CreateRectRgn(width / 2, 0, width, height)
        };
        if (square == 0 || CombineRgn(rounded, rounded, square, 2) == 0)
        {
            if (square != 0) DeleteObject(square);
            DeleteObject(rounded);
            Diagnostics.Record("window.shape.failed", "Could not create the dock outline.");
            return;
        }
        DeleteObject(square);
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (SetWindowRgn(hwnd, rounded, true) == 0)
        {
            DeleteObject(rounded);
            Diagnostics.Record("window.shape.failed", "Could not apply the dock outline.");
            return;
        }
        // Windows owns the region after SetWindowRgn succeeds.
        dockShape = shape;
    }

    private void ClearDockWindowShape()
    {
        SetWindowRgn(WinRT.Interop.WindowNative.GetWindowHandle(this), 0, true);
        dockShape = null;
    }

    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(nint destination, nint first, nint second, int mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
}
