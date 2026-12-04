/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native About and keyboard-accessible publication footer
 * Human guidance: preserve publication links, identity and idle visibility in WinUI 3
 * Modified with AI: OpenAI Codex; size and wrap publication links for Focus
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.Reflection;
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel;
using Windows.System;
using Windows.UI.ViewManagement;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Keeps project, authorship and shared legal destinations independent of navigation state.</summary>
internal static class WindowsPublication
{
    public const string Repository = "https://github.com/umbertotechnopreneur/MarkVibe";
    public const string SuiteRepository = "https://github.com/umbertotechnopreneur/VibeKit";
    public const string Initiative = "https://github.com/umbertotechnopreneur/VibeWare";
    public const string Author = "https://umbertogiacobbi.biz";
    public const string Manifesto = Author + "/vibeware/manifesto";
    public const string Terms = Author + "/terms/";
    public const string Privacy = Author + "/privacy/";
    public const string License = Repository + "/blob/main/LICENSE";

    /// <summary>Creates a native hyperlink whose destination can open only on activation.</summary>
    public static HyperlinkButton Link(string label, string url)
    {
        var text = T(label);
        var link = new HyperlinkButton
        {
            Content = text, NavigateUri = new Uri(url), Padding = new Thickness(8, 4, 8, 4)
        };
        ToolTipService.SetToolTip(link, text);
        return link;
    }

    /// <summary>Displays the running packaged version, or the executable's version during development.</summary>
    public static string Version()
    {
        try
        {
            var version = Package.Current.Id.Version;
            return $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            var assembly = typeof(WindowsPublication).Assembly;
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return informational?.Split('+')[0] ?? assembly.GetName().Version?.ToString() ?? T("Development");
        }
    }
}

/// <summary>Provides a compact About action with a fixed place in the footer.</summary>
internal sealed class WindowsFooter : UserControl
{
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly HyperlinkButton _about = new()
    {
        Padding = new Thickness(8, 4, 8, 4),
        VerticalAlignment = VerticalAlignment.Center,
        FontSize = WindowsThemeResources.Size("UiTextSize13")
    };
    private Storyboard? _fade;
    private bool _pointerInside;

    /// <summary>Lets the shell coordinate About with its other dialogs.</summary>
    public event Action? AboutRequested;

    /// <summary>Creates one keyboard-accessible link and reserves its space while it fades.</summary>
    public WindowsFooter()
    {
        var surface = new Grid { Background = (Brush)Application.Current.Resources["TransparentSurfaceBrush"] };
        surface.Children.Add(_about);
        Content = surface;
        AutomationProperties.SetAutomationId(_about, "FooterAbout");
        _about.Click += (_, _) => AboutRequested?.Invoke();
        UpdateCaption();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PointerEntered += OnPointerEntered;
        PointerExited += OnPointerExited;
        GotFocus += OnGotFocus;
        LostFocus += OnLostFocus;
        _idle.Tick += FadeAfterIdle;
    }

    /// <summary>Shows a short caption while preserving the full accessible name.</summary>
    private void UpdateCaption()
    {
        var description = T("About MarkVibe");
        _about.Content = T("About…");
        AutomationProperties.SetName(_about, description);
        WindowsControlHints.SetDescription(_about, description);
        WindowsUiFont.ApplyTo(_about);
    }

    /// <summary>Subscribes for localization only as long as the footer is on screen.</summary>
    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        UiStrings.Changed += UpdateCaption;
        UpdateCaption();
        Reveal();
        ScheduleFade();
    }

    /// <summary>Releases animation and localization hooks when detached from the window.</summary>
    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        UiStrings.Changed -= UpdateCaption;
        _pointerInside = false;
        Reveal();
    }

    /// <summary>Reveals links while the pointer is over their reserved region.</summary>
    private void OnPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        _pointerInside = true;
        Reveal();
    }

    /// <summary>Restarts the idle interval after pointer interaction.</summary>
    private void OnPointerExited(object sender, PointerRoutedEventArgs args)
    {
        _pointerInside = false;
        ScheduleFade();
    }

    /// <summary>Restores faded links immediately when a keyboard user reaches them.</summary>
    private void OnGotFocus(object sender, RoutedEventArgs args) => Reveal();

    /// <summary>Waits for the next focus target so tabbing away from the action can start the idle interval.</summary>
    private void OnLostFocus(object sender, RoutedEventArgs args) => DispatcherQueue.TryEnqueue(ScheduleFade);

    /// <summary>Starts a new idle interval only while neither pointer nor keyboard is using the footer.</summary>
    private void ScheduleFade()
    {
        _idle.Stop();
        if (IsLoaded && !_pointerInside && !HasFocus())
        {
            _idle.Start();
        }
    }

    /// <summary>Keeps the About action visible and cancels any running opacity transition.</summary>
    private void Reveal()
    {
        _idle.Stop();
        _fade?.Stop();
        _fade = null;
        _about.Opacity = 1;
    }

    /// <summary>Fades after 30 seconds without changing layout or tab order.</summary>
    private void FadeAfterIdle(object? sender, object args)
    {
        _idle.Stop();
        if (!IsLoaded || _pointerInside || HasFocus())
        {
            return;
        }

        if (!new UISettings().AnimationsEnabled)
        {
            _about.Opacity = 0;
            return;
        }

        var animation = new DoubleAnimation { To = 0, Duration = new Duration(TimeSpan.FromSeconds(3)) };
        Storyboard.SetTarget(animation, _about);
        Storyboard.SetTargetProperty(animation, "Opacity");
        _fade = new Storyboard();
        _fade.Children.Add(animation);
        _fade.Begin();
    }

    /// <summary>Checks the active native focus target for membership of the footer.</summary>
    private bool HasFocus()
    {
        var element = XamlRoot == null ? null : FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (element != null)
        {
            if (ReferenceEquals(this, element))
            {
                return true;
            }
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
    }
}

/// <summary>Shows the product version, usage, attribution and explicit publishing actions in native controls.</summary>
internal static class WindowsAboutDialog
{
    /// <summary>Opens the native About dialog owned by the supplied shell.</summary>
    public static async Task ShowAsync(XamlRoot root, Func<Task<string>>? emailDiagnostics = null,
        CancellationToken lifetime = default)
    {
        lifetime.ThrowIfCancellationRequested();
        var scroll = WindowsDialogs.Scroll(new AboutView(emailDiagnostics));
        scroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Content = scroll,
            CloseButtonText = T("Close"),
            DefaultButton = ContentDialogButton.Close
        };
        WindowsDialogs.SetTitle(dialog, T("About MarkVibe"));
        dialog.PreviewKeyDown += (_, args) => ScrollAboutOnPageKey(scroll, args);
        using var closing = WindowsDialogs.DismissOnCancellation(dialog, lifetime);
        await WindowsDialogs.ShowScrollableAsync(dialog, scroll, 548);
    }

    /// <summary>Scrolls the About body from the keyboard while focus stays on its current control.</summary>
    private static void ScrollAboutOnPageKey(ScrollViewer scroll, KeyRoutedEventArgs args)
    {
        var current = scroll.VerticalOffset;
        var limit = scroll.ScrollableHeight;
        double? offset = args.Key switch
        {
            VirtualKey.PageUp => current - scroll.ViewportHeight,
            VirtualKey.PageDown => current + scroll.ViewportHeight,
            VirtualKey.Home => 0,
            VirtualKey.End => limit,
            _ => null
        };
        if (offset is double requested)
        {
            var target = Math.Clamp(requested, 0, limit);
            if (target != current)
            {
                args.Handled = scroll.ChangeView(null, target, null, disableAnimation: true);
            }
        }
    }
}
