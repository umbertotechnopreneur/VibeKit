/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared glass chrome for native floating viewers
 * Human guidance: use the Focus glass material, physical-pixel outline and hover elevation
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace MarkVibe.Windows;

/// <summary>Applies the Focus material and elevation to a floating native viewer surface.</summary>
internal sealed class WindowsViewerGlass
{
    private readonly Border _surface;
    private readonly Thickness _contentPadding;
    private readonly AccessibilitySettings _accessibility = new();
    private readonly ThemeShadow _shadow = new();
    private readonly List<UIElement> _receivers = [];
    private XamlRoot? _window;
    private bool _trackingContrast;
    private bool _hovered;
    private bool _keyboardFocused;
    private bool _hostEmphasis;
    private bool _shadowEnabled = true;

    /// <summary>Attaches the glass treatment to a border whose layout remains owned by its caller.</summary>
    private WindowsViewerGlass(Border surface, UIElement[] receivers)
    {
        _surface = surface;
        _contentPadding = surface.Padding;
        _receivers.AddRange(receivers);
        surface.Loaded += OnLoaded;
        surface.Unloaded += OnUnloaded;
        surface.PointerEntered += OnPointerEntered;
        surface.PointerExited += OnPointerExited;
        surface.GotFocus += FocusWithinChanged;
        surface.LostFocus += FocusWithinChanged;
        UpdatePresentation();
        if (surface.IsLoaded)
        {
            StartTracking();
        }
    }

    /// <summary>Attaches acrylic, a rounded outline and a shadow cast onto the supplied sibling viewer surfaces.</summary>
    internal static WindowsViewerGlass Attach(Border surface, params UIElement[] receivers) => new(surface, receivers);

    /// <summary>Mirrors hover and focus when a composite viewer owns hit testing for this glass surface.</summary>
    internal void SetHostEmphasis(bool emphasized)
    {
        if (_hostEmphasis != emphasized)
        {
            _hostEmphasis = emphasized;
            UpdatePresentation();
        }
    }

    /// <summary>Adds another viewer surface that can receive the floating panel's shadow.</summary>
    internal void AddShadowReceiver(UIElement receiver)
    {
        if (!_receivers.Contains(receiver))
        {
            _receivers.Add(receiver);
            UpdateShadowReceivers();
            UpdatePresentation();
        }
    }

    /// <summary>Suppresses elevation while a viewer surface is embedded within its usual shadow receiver.</summary>
    internal void SetShadowEnabled(bool enabled)
    {
        _shadowEnabled = enabled;
        UpdateShadowReceivers();
        UpdatePresentation();
    }

    /// <summary>Starts tracking the owning window when a newly mounted panel is ready.</summary>
    private void OnLoaded(object sender, RoutedEventArgs args) => StartTracking();

    /// <summary>Refreshes monitor and accessibility subscriptions for the current native host.</summary>
    private void StartTracking()
    {
        _window = _surface.XamlRoot;
        if (_window != null)
        {
            _window.Changed += XamlRootChanged;
        }
        try
        {
            _accessibility.HighContrastChanged += ContrastChanged;
            _trackingContrast = true;
        }
        catch (COMException error) when (error.HResult == unchecked((int)0x80070490))
        {
            // Some desktop sessions expose contrast without notifying about changes.
        }
        UpdateShadowReceivers();
        _keyboardFocused = ContainsKeyboardFocus();
        UpdatePresentation();
    }

    /// <summary>Releases process and window subscriptions when the floating panel leaves the tree.</summary>
    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (_window != null)
        {
            _window.Changed -= XamlRootChanged;
            _window = null;
        }
        if (_trackingContrast)
        {
            _accessibility.HighContrastChanged -= ContrastChanged;
            _trackingContrast = false;
        }
        _hovered = false;
        _keyboardFocused = false;
        _surface.Shadow = null;
        _shadow.Receivers.Clear();
    }

    /// <summary>Updates the stroke when the viewer moves between display scales.</summary>
    private void XamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdatePresentation();

    /// <summary>Updates contrast-dependent depth on the owning UI thread.</summary>
    private void ContrastChanged(AccessibilitySettings sender, object args) =>
        _surface.DispatcherQueue.TryEnqueue(() =>
        {
            if (_surface.IsLoaded)
            {
                UpdatePresentation();
            }
        });

    /// <summary>Raises the glass and strengthens its outline under the pointer.</summary>
    private void OnPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        _hovered = true;
        UpdatePresentation();
    }

    /// <summary>Restores the resting outline and elevation after hover.</summary>
    private void OnPointerExited(object sender, PointerRoutedEventArgs args)
    {
        _hovered = false;
        UpdatePresentation();
    }

    /// <summary>Uses the final focus target so keyboard movement between buttons keeps the material stable.</summary>
    private void FocusWithinChanged(object sender, RoutedEventArgs args) =>
        _surface.DispatcherQueue.TryEnqueue(() =>
        {
            var keyboardFocused = ContainsKeyboardFocus();
            if (_keyboardFocused != keyboardFocused)
            {
                _keyboardFocused = keyboardFocused;
                UpdatePresentation();
            }
        });

    /// <summary>Leaves the resting material in place when focus was assigned by a pointer or setup code.</summary>
    private bool ContainsKeyboardFocus() =>
        _window is { } root && FocusManager.GetFocusedElement(root) is Control { FocusState: FocusState.Keyboard } control
        && IsWithin(control, _surface);

    /// <summary>Sets the outline in device pixels while reserving identical inner space at both stroke weights.</summary>
    private void UpdatePresentation()
    {
        var pixel = 1 / (_surface.XamlRoot?.RasterizationScale ?? 1);
        var active = _hovered || _keyboardFocused || _hostEmphasis;
        var stroke = active ? pixel * 2 : pixel;
        var inset = pixel * 2 - stroke;
        _surface.BorderThickness = new Thickness(stroke);
        _surface.Padding = new Thickness(_contentPadding.Left + inset, _contentPadding.Top + inset,
            _contentPadding.Right + inset, _contentPadding.Bottom + inset);
        _surface.Style = (Style)Application.Current.Resources[active ? "ViewerGlassHoverStyle" : "ViewerGlassIdleStyle"];
        var elevated = _shadowEnabled && !_accessibility.HighContrast && _shadow.Receivers.Count > 0;
        _surface.Shadow = elevated ? _shadow : null;
        _surface.Translation = new Vector3(0, 0, elevated ? active ? 32 : 20 : 0);
    }

    /// <summary>Registers only receivers that share the same window and do not contain the shadow caster.</summary>
    private void UpdateShadowReceivers()
    {
        _surface.Shadow = null;
        _shadow.Receivers.Clear();
        if (!_shadowEnabled || _surface.XamlRoot is not { } root)
        {
            return;
        }
        foreach (var receiver in _receivers)
        {
            if (receiver.XamlRoot == root && !IsWithin(_surface, receiver))
            {
                _shadow.Receivers.Add(receiver);
            }
        }
    }

    /// <summary>Checks the current visual ancestry after an input target or glass caster is reparented.</summary>
    private static bool IsWithin(DependencyObject element, DependencyObject ancestor)
    {
        for (DependencyObject? current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }
        return false;
    }
}
