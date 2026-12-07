/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native zoom surface for the document viewers
 * Human guidance: float the zoom controls over the active viewer
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.Globalization;
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Displays the viewer's zoom and delegates magnification and fitting to its host.</summary>
public sealed partial class WindowsViewerZoomBar : UserControl
{
    private readonly WindowsViewerGlass _glass;
    private double _percentage = 100;

    internal event Action? ZoomOutRequested;
    internal event Action? ZoomInRequested;
    internal event Action? FitHorizontalRequested;
    internal event Action? FitVerticalRequested;

    /// <summary>Builds the reusable native overlay and labels its controls for the current locale.</summary>
    public WindowsViewerZoomBar()
    {
        InitializeComponent();
        _glass = WindowsViewerGlass.Attach(ZoomSurface);
        ApplyLabels();
    }

    /// <summary>Displays a percentage, such as 100 for the viewer's nominal scale.</summary>
    internal void UpdateZoom(double percentage, bool canZoomOut = true, bool canZoomIn = true)
    {
        if (double.IsFinite(percentage) && percentage > 0 && _percentage != percentage)
        {
            _percentage = percentage;
            ApplyPercentage();
        }
        ZoomOutButton.IsEnabled = canZoomOut;
        ZoomInButton.IsEnabled = canZoomIn;
    }

    /// <summary>Disables the fit directions that are currently unavailable to the host viewer.</summary>
    internal void SetFitAvailability(bool horizontal, bool vertical)
    {
        FitHorizontalButton.IsEnabled = horizontal;
        FitVerticalButton.IsEnabled = vertical;
    }

    /// <summary>Registers a separate viewer surface behind the zoom bar to receive its shadow.</summary>
    internal void AddShadowReceiver(UIElement receiver) => _glass.AddShadowReceiver(receiver);

    /// <summary>Refreshes localization while the native bar is mounted.</summary>
    private void BarLoaded(object sender, RoutedEventArgs args)
    {
        UiStrings.Changed += ApplyLabels;
        ApplyLabels();
        WindowsUiFont.ApplyTo(this);
    }

    /// <summary>Releases the process-wide localization subscription when the bar is detached.</summary>
    private void BarUnloaded(object sender, RoutedEventArgs args) => UiStrings.Changed -= ApplyLabels;

    /// <summary>Refreshes the labels for assistive technology and icon tooltips.</summary>
    private void ApplyLabels()
    {
        AutomationProperties.SetName(this, T("Viewer zoom"));
        ApplyLabel(ZoomOutButton, "Zoom out");
        ApplyLabel(ZoomInButton, "Zoom in");
        ApplyLabel(FitHorizontalButton, "Fit width");
        ApplyLabel(FitVerticalButton, "Fit height");
        ApplyPercentage();
    }

    /// <summary>Shares a localized name between the native button and its tooltip.</summary>
    private static void ApplyLabel(Button button, string key)
    {
        var label = T(key);
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
    }

    /// <summary>Updates the visible zoom value and its localized accessibility label together.</summary>
    private void ApplyPercentage()
    {
        var percentage = (_percentage / 100).ToString(_percentage < 10 ? "P1" : "P0", CultureInfo.CurrentUICulture);
        ZoomPercentage.Text = percentage;
        AutomationProperties.SetName(ZoomPercentage, $"{T("Zoom level")} {percentage}");
    }

    /// <summary>Asks the host to decrease magnification.</summary>
    private void RequestZoomOut(object sender, RoutedEventArgs args) => ZoomOutRequested?.Invoke();

    /// <summary>Asks the host to increase magnification.</summary>
    private void RequestZoomIn(object sender, RoutedEventArgs args) => ZoomInRequested?.Invoke();

    /// <summary>Asks the host to fit content to the viewer's width.</summary>
    private void RequestFitHorizontal(object sender, RoutedEventArgs args) => FitHorizontalRequested?.Invoke();

    /// <summary>Asks the host to fit content to the viewer's height.</summary>
    private void RequestFitVertical(object sender, RoutedEventArgs args) => FitVerticalRequested?.Invoke();
}
