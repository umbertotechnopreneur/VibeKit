/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native frame and elevation for segmented selectors
 * Human guidance: align the shape, pixel outline and subtle shadow of each segmented selector
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace MarkVibe.Windows;

/// <summary>Provides the shared rounded surface, monitor-aware outline and shadow for segmented selectors.</summary>
public sealed partial class WindowsSegmentedSelector
{
    private readonly AccessibilitySettings _materialAccessibility = new();
    private readonly ThemeShadow _frameShadow = new();
    private Border? _segmentSurface;
    private UIElement? _shadowReceiver;
    private XamlRoot? _materialRoot;
    private bool _observingContrast;

    /// <summary>Installs the shared frame template and follows the display while the selector is on screen.</summary>
    private void InitializeMaterial()
    {
        Style = (Style)Application.Current.Resources["FocusSegmentFrameStyle"];
        Loaded += OnMaterialLoaded;
        Unloaded += OnMaterialUnloaded;
    }

    /// <summary>Connects the native border to its sibling receiver whenever WinUI replaces the template.</summary>
    protected override void OnApplyTemplate()
    {
        DetachFrameShadow();
        base.OnApplyTemplate();
        _segmentSurface = GetTemplateChild("SegmentSurface") as Border;
        _shadowReceiver = GetTemplateChild("ShadowReceiver") as UIElement;
        if (_materialRoot != null)
        {
            UpdateFrameShadow();
        }
    }

    /// <summary>Tracks the window's display scale and contrast settings after the control enters the tree.</summary>
    private void OnMaterialLoaded(object sender, RoutedEventArgs args)
    {
        _materialRoot = XamlRoot;
        _materialRoot.Changed += OnMaterialRootChanged;
        try
        {
            _materialAccessibility.HighContrastChanged += OnMaterialContrastChanged;
            _observingContrast = true;
        }
        catch (COMException error) when (error.HResult == unchecked((int)0x80070490))
        {
            // Some desktop sessions expose the current contrast setting without a change notification.
        }
        UpdateFrameThickness();
        UpdateFrameShadow();
    }

    /// <summary>Removes window and system subscriptions when the selector is unloaded or reparented.</summary>
    private void OnMaterialUnloaded(object sender, RoutedEventArgs args)
    {
        if (_materialRoot != null)
        {
            _materialRoot.Changed -= OnMaterialRootChanged;
            _materialRoot = null;
        }
        if (_observingContrast)
        {
            _materialAccessibility.HighContrastChanged -= OnMaterialContrastChanged;
            _observingContrast = false;
        }
        DetachFrameShadow();
    }

    /// <summary>Keeps the outline one physical pixel wide when the window crosses displays.</summary>
    private void OnMaterialRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateFrameThickness();

    /// <summary>Converts the device pixel to layout units while preserving the live theme brush.</summary>
    private void UpdateFrameThickness()
    {
        var pixel = 1 / (_materialRoot?.RasterizationScale ?? 1);
        if (BorderThickness.Left != pixel)
        {
            BorderThickness = new Thickness(pixel);
        }
    }

    /// <summary>Revisits native elevation on the UI thread when Windows updates its contrast mode.</summary>
    private void OnMaterialContrastChanged(AccessibilitySettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_materialRoot != null)
            {
                UpdateFrameShadow();
            }
        });

    /// <summary>Casts a low shadow onto a sibling behind the selector when the active theme permits it.</summary>
    private void UpdateFrameShadow()
    {
        DetachFrameShadow();
        if (_segmentSurface == null || _shadowReceiver == null || _materialAccessibility.HighContrast)
        {
            return;
        }
        _frameShadow.Receivers.Add(_shadowReceiver);
        _segmentSurface.Translation = new Vector3(0, 0, 4);
        _segmentSurface.Shadow = _frameShadow;
    }

    /// <summary>Clears the previous shadow before replacing the template, contrast mode or window.</summary>
    private void DetachFrameShadow()
    {
        if (_segmentSurface != null)
        {
            _segmentSurface.Shadow = null;
            _segmentSurface.Translation = Vector3.Zero;
        }
        _frameShadow.Receivers.Clear();
    }
}
