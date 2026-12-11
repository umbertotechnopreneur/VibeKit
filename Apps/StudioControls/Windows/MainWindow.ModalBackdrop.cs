using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using global::Windows.Storage.Pickers;
using global::Windows.UI.ViewManagement;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private Border? modalBackdrop;
    private int modalBackdropUsers;

    private StudioDialog Dialog(string title, FrameworkElement? body, string primary = "Save", string close = "Cancel",
        double preferredWidth = StudioDialog.StandardWidth, double preferredHeight = StudioDialog.StandardHeight)
    {
        var dialog = new StudioDialog(root)
        {
            PreferredWidth = preferredWidth,
            PreferredHeight = preferredHeight,
            Title = localization.Text(title),
            Content = body,
            PrimaryButtonText = localization.Text(primary),
            CloseButtonText = localization.Text(close),
            DefaultButton = string.IsNullOrEmpty(primary) ? ContentDialogButton.Close : ContentDialogButton.Primary
        };
        SetDialogHelp(dialog, primary, close);
        return dialog;
    }

    /// <summary>Places a live blur behind an app-owned dialog for the duration of its modal session.</summary>
    private async Task<ContentDialogResult> ShowModalAsync(StudioDialog dialog)
    {
        bool blur = !new AccessibilitySettings().HighContrast && systemSettings.AdvancedEffectsEnabled;
        if (blur && modalBackdropUsers++ == 0)
        {
            modalBackdrop = new Border { IsHitTestVisible = false, Background = new ModalBlurBrush() };
            AutomationProperties.SetAccessibilityView(modalBackdrop, AccessibilityView.Raw);
            windowSurface.Children.Add(modalBackdrop);
        }
        try { return await dialog.ShowInHostAsync(); }
        finally
        {
            if (blur && --modalBackdropUsers == 0 && modalBackdrop is { } backdrop)
            {
                windowSurface.Children.Remove(backdrop);
                backdrop.Background = null;
                modalBackdrop = null;
            }
        }
    }

    private async Task<string?> PickLocalFileAsync(params string[] extensions)
    {
        var picker = new FileOpenPicker();
        foreach (string extension in extensions) picker.FileTypeFilter.Add(extension);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        return closed ? null : file?.Path;
    }

    private async Task<string?> PickSavePathAsync(string suggestedName, string typeName, string extension)
    {
        var picker = new FileSavePicker { SuggestedFileName = suggestedName };
        picker.FileTypeChoices.Add(typeName, new[] { extension });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSaveFileAsync();
        return closed ? null : file?.Path;
    }
}

internal sealed partial class ModalBlurBrush : XamlCompositionBrushBase
{
    private CompositionBackdropBrush? backdrop;
    private CompositionEffectBrush? effectBrush;

    protected override void OnConnected()
    {
        if (effectBrush is not null) return;
        try
        {
            var compositor = CompositionTarget.GetCompositorForCurrentThread();
            backdrop = compositor.CreateBackdropBrush();
            using var effect = new GaussianBlurEffect
            {
                BlurAmount = 8f,
                BorderMode = EffectBorderMode.Hard,
                Source = new CompositionEffectSourceParameter("content")
            };
            using var factory = compositor.CreateEffectFactory(effect);
            effectBrush = factory.CreateBrush();
            effectBrush.SetSourceParameter("content", backdrop);
            CompositionBrush = effectBrush;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or NotSupportedException)
        {
            OnDisconnected();
            Diagnostics.Record("modal.blur", error);
        }
    }

    protected override void OnDisconnected()
    {
        CompositionBrush = null;
        effectBrush?.Dispose();
        effectBrush = null;
        backdrop?.Dispose();
        backdrop = null;
    }
}
