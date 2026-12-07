/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared theme and viewport for native dialogs
 * Human guidance: keep native dialogs usable in the app's light, dark and compact layouts
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Applies the owning window's presentation to native dialog popups.</summary>
internal static class WindowsDialogs
{
    private const double WindowGutter = 32;
    private const double HorizontalPadding = 48;
    private const double TitleAndActionsHeight = 184;

    /// <summary>Describes the dialog's clamped outer width and available body dimensions.</summary>
    internal readonly record struct Viewport(double OuterWidth, double ContentWidth, double ContentHeight)
    {
        /// <summary>Caps the standard minimum dialog width at the space available.</summary>
        internal double StandardMinimumWidth => Math.Min(320, OuterWidth);
    }

    /// <summary>Sets the native Focus title with the same accessible name as the dialog.</summary>
    public static void SetTitle(ContentDialog dialog, string title) => SetTitle(dialog, title, showDismiss: true);

    /// <summary>Builds the title appropriate to the dialog's native dismissal controls.</summary>
    private static void SetTitle(ContentDialog dialog, string title, bool showDismiss)
    {
        var resources = Application.Current.Resources;
        var heading = new TextBlock
        {
            Text = title,
            Style = (Style)resources["DialogHeadingStyle"]
        };
        AutomationProperties.SetName(dialog, title);
        if (!showDismiss)
        {
            dialog.Title = heading;
            return;
        }

        var close = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = (double)resources["UiIconSize14"] },
            Style = (Style)resources["FocusHeaderButtonStyle"],
            VerticalAlignment = VerticalAlignment.Top
        };
        var closeName = T("Close");
        AutomationProperties.SetName(close, closeName);
        AutomationProperties.SetAutomationId(close, "DialogDismiss");
        WindowsControlHints.SetDescription(close, closeName);
        close.Click += (_, _) => dialog.Hide();

        dialog.Title = new WindowsPanelHeader
        {
            ColumnGap = 12,
            Heading = heading,
            DismissButton = close
        };
    }

    /// <summary>Highlights the main visible action without changing the dialog's keyboard default.</summary>
    internal static void HighlightAction(ContentDialog dialog, ContentDialogButton action)
    {
        var style = (Style)Application.Current.Resources["FocusDialogActionStyle"];
        if (action == ContentDialogButton.Primary)
        {
            dialog.PrimaryButtonStyle = style;
        }
        else if (action == ContentDialogButton.Close)
        {
            dialog.CloseButtonStyle = style;
        }
    }

    /// <summary>Copies shared dialog template values while preserving any local override.</summary>
    internal static void ApplyResourceOverrides(ContentDialog dialog, string groupKey)
    {
        // The group already belongs to the application resource tree. WinUI cannot reparent it.
        var group = (ResourceDictionary)Application.Current.Resources[groupKey];
        var resources = dialog.Resources;
        foreach (var entry in group)
        {
            if (!resources.ContainsKey(entry.Key))
            {
                resources.Add(entry.Key, entry.Value);
            }
        }
    }

    /// <summary>Creates a vertically scrolling content area within the native action bar.</summary>
    public static ScrollViewer Scroll(FrameworkElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        ZoomMode = ZoomMode.Disabled
    };

    /// <summary>Measures a dialog body against the owner's window using the supplied limits.</summary>
    internal static Viewport MeasureViewport(XamlRoot root, double maximumWidth, double minimumWidth = HorizontalPadding,
        double chromeHeight = TitleAndActionsHeight, double minimumHeight = 0, double maximumHeight = double.PositiveInfinity)
    {
        var width = Math.Clamp(root.Size.Width - WindowGutter, minimumWidth, maximumWidth);
        var contentHeight = Math.Clamp(root.Size.Height - chromeHeight, minimumHeight, maximumHeight);
        return new Viewport(width, width - HorizontalPadding, contentHeight);
    }

    /// <summary>Arranges once and follows root changes until the caller disposes the subscription.</summary>
    internal static IDisposable TrackResize(XamlRoot root, Action<XamlRoot> arrange) => new ResizeSubscription(root, arrange);

    /// <summary>Keeps a dialog's resize callback attached only while its owner needs it.</summary>
    private sealed class ResizeSubscription : IDisposable
    {
        private readonly Action<XamlRoot> _arrange;
        private XamlRoot? _root;

        /// <summary>Applies the initial arrangement before observing further changes.</summary>
        internal ResizeSubscription(XamlRoot root, Action<XamlRoot> arrange)
        {
            _arrange = arrange;
            _arrange(root);
            root.Changed += OnRootChanged;
            _root = root;
        }

        /// <summary>Reapplies dialog layout after the owning root changes.</summary>
        private void OnRootChanged(XamlRoot root, XamlRootChangedEventArgs args) => _arrange(root);

        /// <summary>Detaches the callback from the owning root.</summary>
        public void Dispose()
        {
            if (_root is { } root)
            {
                root.Changed -= OnRootChanged;
                _root = null;
            }
        }
    }

    /// <summary>Limits a long dialog's content to the available window space while its actions remain visible.</summary>
    public static async Task ShowScrollableAsync(ContentDialog dialog, ScrollViewer scroll, double maximumWidth)
    {
        dialog.Resources["ContentDialogMaxWidth"] = maximumWidth;

        /// <summary>Adapts the existing scroll viewport to resize and display-scale changes.</summary>
        void Arrange(XamlRoot root)
        {
            var viewport = MeasureViewport(root, maximumWidth, maximumHeight: 580);
            dialog.Resources["ContentDialogMinWidth"] = viewport.StandardMinimumWidth;
            scroll.Width = viewport.ContentWidth;
            scroll.MaxHeight = viewport.ContentHeight;
        }

        using var resize = TrackResize(dialog.XamlRoot, Arrange);
        await ShowAsync(dialog);
    }

    /// <summary>Requests a compact native confirmation with the neutral action focused first.</summary>
    internal static async Task<bool> ConfirmAsync(DesktopDialogService dialogs, XamlRoot? root, string title, string message, string action,
        CancellationToken token = default)
    {
        var request = new DesktopDialogRequest(DesktopDialogKind.Confirmation, T(title), T(message), T(action),
            CloseAction: T("Cancel"));
        return await PresentChoiceAsync(dialogs, root, request, compact: true, token: token) == ContentDialogResult.Primary;
    }

    /// <summary>Offers a native choice with all of the requested actions, returning None on cancellation.</summary>
    internal static Task<ContentDialogResult> ShowChoiceAsync(DesktopDialogService dialogs, XamlRoot? root, DesktopDialogRequest request,
        CancellationToken token = default) => PresentChoiceAsync(dialogs, root, request, compact: false, token: token);

    /// <summary>Posts native dismissal to the dialog's dispatcher when its request is canceled.</summary>
    internal static CancellationTokenRegistration DismissOnCancellation(ContentDialog dialog, CancellationToken token)
    {
        var dispatcher = dialog.DispatcherQueue;
        return token.Register(() => dispatcher.TryEnqueue(dialog.Hide));
    }

    /// <summary>Uses the established native presenter and accepts results only during the request lifetime.</summary>
    private static async Task<ContentDialogResult> PresentChoiceAsync(DesktopDialogService dialogs, XamlRoot? root,
        DesktopDialogRequest request, bool compact,
        CancellationToken token)
    {
        if (root == null)
        {
            return ContentDialogResult.None;
        }

        var result = ContentDialogResult.None;
        await dialogs.ShowAsync(request, async lifetime =>
        {
            var choice = await ShowChoiceContentAsync(root, request, lifetime, compact);
            if (!lifetime.IsCancellationRequested)
            {
                result = choice;
            }
        }, token);
        return result;
    }

    /// <summary>Presents a choice inside an acquired modal slot and dismisses it when the request ends.</summary>
    internal static async Task<ContentDialogResult> ShowChoiceContentAsync(XamlRoot root, DesktopDialogRequest request,
        CancellationToken lifetime, bool compact = false)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = request.Title,
            Content = new TextBlock { Text = request.Message ?? "", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = request.PrimaryAction ?? "",
            SecondaryButtonText = request.SecondaryAction ?? "",
            CloseButtonText = request.CloseAction ?? T("Close"),
            DefaultButton = ContentDialogButton.Close
        };
        using var closing = DismissOnCancellation(dialog, lifetime);
        return compact ? await ShowConfirmationAsync(dialog) : await ShowAsync(dialog);
    }

    /// <summary>Shows a compact native confirmation that initially focuses its Cancel button.</summary>
    public static Task<ContentDialogResult> ShowConfirmationAsync(ContentDialog dialog)
    {
        var resources = dialog.Resources;
        resources["ContentDialogMinWidth"] = Math.Min(440, Math.Max(0, dialog.XamlRoot.Size.Width - WindowGutter));
        ApplyResourceOverrides(dialog, "CompactConfirmationLayoutResources");
        ApplyResourceOverrides(dialog, "DialogWithoutSeparatorResources");
        // The native default would paint Cancel with a second accent. Focus the neutral button on opening instead.
        dialog.DefaultButton = ContentDialogButton.None;
        AutomationProperties.SetAutomationId(dialog, "DocumentConfirmation");
        return ShowAsync(dialog, compactConfirmation: true);
    }

    /// <summary>Shows a native dialog using the theme of its owning window.</summary>
    public static Task<ContentDialogResult> ShowAsync(ContentDialog dialog) => ShowAsync(dialog, compactConfirmation: false);

    /// <summary>Mirrors the host theme for as long as the native popup is displayed.</summary>
    private static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, bool compactConfirmation)
    {
        var root = dialog.XamlRoot;
        var host = root.Content as FrameworkElement;
        var resources = Application.Current.Resources;
        dialog.Style = (Style)resources["FocusDialogStyle"];
        ApplyResourceOverrides(dialog, "FocusDialogChromeResources");
        if (dialog.Title is string title)
        {
            SetTitle(dialog, title, showDismiss: !compactConfirmation);
        }
        if (dialog.ReadLocalValue(ContentDialog.CloseButtonStyleProperty) == DependencyProperty.UnsetValue)
        {
            HighlightAction(dialog, string.IsNullOrEmpty(dialog.PrimaryButtonText)
                ? ContentDialogButton.Close
                : ContentDialogButton.Primary);
        }
        using var paper = new WindowsPaperSurface.DialogLayer(dialog);
        var existingPopups = VisualTreeHelper.GetOpenPopupsForXamlRoot(root).ToHashSet();
        Rectangle? veil = null;

        /// <summary>Maintains the modal's single physical pixel frame across display scale changes.</summary>
        void SetDialogStroke(XamlRoot sender) =>
            dialog.BorderThickness = new Thickness(1 / sender.RasterizationScale);

        /// <summary>Applies the current host theme to the popup's separate visual tree.</summary>
        void ApplyTheme(FrameworkElement sender, object args)
        {
            dialog.RequestedTheme = sender.ActualTheme;
            if (veil != null)
            {
                veil.RequestedTheme = sender.ActualTheme;
            }
        }

        /// <summary>Refreshes the popup's resolved font when the UI preference changes.</summary>
        void ApplyFont() => WindowsUiFont.ApplyTo(dialog);

        /// <summary>Applies typography and fallback tooltips after WinUI creates the native action buttons.</summary>
        void ApplyOpenedPresentation(ContentDialog sender, ContentDialogOpenedEventArgs args)
        {
            veil = StylePopupVeil(sender, existingPopups, compactConfirmation);
            ApplyFont();
            ApplyNativeChrome(sender, compactConfirmation, focusCancel: compactConfirmation);
        }

        if (host != null)
        {
            dialog.RequestedTheme = host.ActualTheme;
            host.ActualThemeChanged += ApplyTheme;
        }
        using var stroke = TrackResize(root, SetDialogStroke);
        dialog.Opened += ApplyOpenedPresentation;
        WindowsUiFont.Changed += ApplyFont;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            if (host != null) { host.ActualThemeChanged -= ApplyTheme; }
            dialog.Opened -= ApplyOpenedPresentation;
            WindowsUiFont.Changed -= ApplyFont;
        }
    }

    /// <summary>Styles the live smoke rectangle that WinUI moves from the dialog template into a second popup.</summary>
    private static Rectangle? StylePopupVeil(ContentDialog dialog, IReadOnlySet<Popup> existingPopups, bool compactConfirmation)
    {
        var root = dialog.XamlRoot;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
        {
            if (existingPopups.Contains(popup) || popup.Child is not Rectangle smoke)
            {
                continue;
            }
            // WinUI can also create an unnamed, window-sized rectangle while the template is being prepared.
            var nativeFallback = string.IsNullOrEmpty(smoke.Name) &&
                Math.Abs(smoke.Width - root.Size.Width) <= 1 && Math.Abs(smoke.Height - root.Size.Height) <= 1;
            if (smoke.Name != "SmokeLayerBackground" && !nativeFallback)
            {
                continue;
            }
            smoke.RequestedTheme = dialog.RequestedTheme;
            smoke.ClearValue(Rectangle.FillProperty);
            smoke.Style = (Style)Application.Current.Resources[compactConfirmation ? "FocusConfirmationVeilStyle" : "FocusDialogVeilStyle"];
            return smoke;
        }
        return null;
    }

    /// <summary>Fits the native title and action buttons to Focus while retaining dialog keyboard behavior.</summary>
    private static void ApplyNativeChrome(DependencyObject root, bool compactConfirmation, bool focusCancel)
    {
        if (root is PasswordBox)
        {
            return;
        }

        if (root is ContentControl { Name: "Title", Content: WindowsPanelHeader } title)
        {
            title.HorizontalAlignment = HorizontalAlignment.Stretch;
            title.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        }
        if (compactConfirmation && root is Grid { Name: "CommandSpace" } commands)
        {
            commands.Background = null;
            if (commands.ColumnDefinitions.Count == 5 && (commands.XamlRoot?.Size.Width ?? 0) >= 440)
            {
                commands.HorizontalAlignment = HorizontalAlignment.Right;
                commands.ColumnDefinitions[0].Width = GridLength.Auto;
                commands.ColumnDefinitions[4].Width = GridLength.Auto;
            }
        }
        if (root is Button { Parent: Grid { Name: "CommandSpace" } } action)
        {
            action.HorizontalAlignment = action.Name == "PrimaryButton" ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            action.MinWidth = 94;
            action.Padding = new Thickness(16, 5, 16, 5);
            if (compactConfirmation)
            {
                if (action.Name == "PrimaryButton")
                {
                    AutomationProperties.SetAutomationId(action, "DocumentConfirmationAccept");
                }
                else if (action.Name == "CloseButton")
                {
                    AutomationProperties.SetAutomationId(action, "DocumentConfirmationCancel");
                    if (focusCancel)
                    {
                        action.Focus(FocusState.Programmatic);
                    }
                }
            }
        }
        if (root is ButtonBase button && button is not RepeatButton && ToolTipService.GetToolTip(button) == null)
        {
            var label = button.Content as string ?? AutomationProperties.GetName(button);
            if (!string.IsNullOrWhiteSpace(label))
            {
                ToolTipService.SetToolTip(button, label);
            }
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            ApplyNativeChrome(VisualTreeHelper.GetChild(root, index), compactConfirmation, focusCancel);
        }
    }

}
