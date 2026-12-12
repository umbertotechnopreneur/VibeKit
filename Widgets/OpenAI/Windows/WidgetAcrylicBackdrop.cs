using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace OpenAIUsage.Windows;

// Each window owns its controller. System policy still controls fallback/high contrast.
public sealed class WidgetAcrylicBackdrop(ElementTheme theme) : SystemBackdrop
{
    public static bool IsSupported => DesktopAcrylicController.IsSupported();
    private DesktopAcrylicController? controller;
    private ElementTheme requestedTheme = theme;

    internal void SetTheme(ElementTheme theme)
    {
        if (requestedTheme == theme) return;
        requestedTheme = theme;
        ApplyAppearance();
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);
        if (!IsSupported) return;
        var configuration = GetDefaultSystemBackdropConfiguration(target, xamlRoot);
        controller = new DesktopAcrylicController();
        controller.SetSystemBackdropConfiguration(configuration);
        ApplyAppearance();
        controller.AddSystemBackdropTarget(target);
        Diagnostics.Record("acrylic.ready", "Native desktop acrylic connected; transparent XAML surface.");
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        // WinUI can deliver a final notification after the target has gone away.
        // Passing that target back through the WinRT projection raises E_INVALIDARG.
        if (target is null || xamlRoot is null || controller is null || controller.IsClosed) return;
        try
        {
            base.OnDefaultSystemBackdropConfigurationChanged(target, xamlRoot);
        }
        catch (ArgumentException error) when (error.HResult == unchecked((int)0x80070057))
        {
            Diagnostics.Record("acrylic.target-unavailable", "Skipped an invalid backdrop notification.");
        }
    }

    private void ApplyAppearance()
    {
        if (controller is null || controller.IsClosed) return;
        bool dark = requestedTheme == ElementTheme.Dark;
        controller.TintColor = dark ? ColorHelper.FromArgb(255, 26, 34, 43) : ColorHelper.FromArgb(255, 239, 247, 252);
        controller.FallbackColor = dark ? ColorHelper.FromArgb(255, 26, 34, 43) : ColorHelper.FromArgb(255, 243, 248, 252);
        controller.TintOpacity = dark ? .55f : .6f;
        controller.LuminosityOpacity = .65f;
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        var previous = controller;
        controller = null;
        try
        {
            // This controller has only one target. Closing it releases that target.
            if (previous is { IsClosed: false }) previous.Dispose();
        }
        finally
        {
            base.OnTargetDisconnected(target);
        }
    }
}
