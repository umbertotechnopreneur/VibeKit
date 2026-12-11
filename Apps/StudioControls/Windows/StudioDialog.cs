using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VibeKit.StudioControls.Windows;

internal sealed partial class StudioDialog(FrameworkElement owner) : ContentDialog
{
    internal const double StandardWidth = 520;
    internal const double StandardHeight = 440;
    internal const double ProgressHeight = 280;
    private const double HostMargin = 56;

    internal double PreferredWidth { get; init; } = StandardWidth;
    internal double PreferredHeight { get; init; } = StandardHeight;

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("ContentScrollViewer") is ScrollViewer scroll)
        {
            scroll.VerticalScrollMode = ScrollMode.Enabled;
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
    }

    internal async Task<ContentDialogResult> ShowInHostAsync()
    {
        XamlRoot = owner.XamlRoot;
        RequestedTheme = owner.RequestedTheme;
        double width = Math.Clamp(XamlRoot.Size.Width - HostMargin, 1, PreferredWidth);
        double height = Math.Clamp(XamlRoot.Size.Height - HostMargin, 1, PreferredHeight);
        Resources["ContentDialogMinWidth"] = Resources["ContentDialogMaxWidth"] = width;
        Resources["ContentDialogMinHeight"] = Resources["ContentDialogMaxHeight"] = height;
        return await ShowAsync();
    }
}
