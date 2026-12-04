/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native acrylic reader paper gallery
 * Human guidance: show generously sized samples before applying a paper texture
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Previews the reader's bundled paper tiles at their printed scale using native WinUI controls.</summary>
internal static class WindowsPaperDialog
{
    /// <summary>Returns the accepted paper ID, or null if dismissed. Highlighting a sample does not persist it.</summary>
    public static async Task<string?> ChooseAsync(XamlRoot root, string current, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var gallery = new GridView
        {
            SelectionMode = ListViewSelectionMode.Single,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsItemClickEnabled = false
        };
        AutomationProperties.SetName(gallery, T("Paper"));
        gallery.Items.Add(Sample(ReaderPaper.ThemeBackground, T("Theme background")));
        foreach (var paper in ReaderPaper.Options)
        {
            gallery.Items.Add(Sample(paper.Id, T(paper.Label)));
        }
        var host = (FrameworkElement)root.Content;
        var accessibility = new AccessibilitySettings();
        (bool Contrast, bool Dark)? displayedMode = null;
        var note = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 4, 12),
            Style = (Style)Application.Current.Resources["BodyTextBlockStyle"]
        };
        gallery.Header = note;
        var dialog = new ContentDialog
        {
            XamlRoot = root, Content = gallery, PrimaryButtonText = T("Apply paper"), CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Primary, IsPrimaryButtonEnabled = false
        };
        AutomationProperties.SetAutomationId(dialog, "ReaderPaperDialog");
        WindowsDialogs.SetTitle(dialog, T("Paper"));
        gallery.SelectionChanged += (_, args) =>
        {
            foreach (var tile in args.RemovedItems.OfType<GridViewItem>().Select(item => item.Content).OfType<WindowsPaperSwatchTile>())
            {
                tile.SetSelected(false);
            }
            foreach (var tile in args.AddedItems.OfType<GridViewItem>().Select(item => item.Content).OfType<WindowsPaperSwatchTile>())
            {
                tile.SetSelected(true);
            }
            dialog.IsPrimaryButtonEnabled = gallery.SelectedItem is GridViewItem selected && (string)selected.Tag != current;
        };
        gallery.SelectedItem = gallery.Items.Cast<GridViewItem>().First(item => (string)item.Tag == current);

        /// <summary>Reflows equal-sized samples while leaving the dialog actions outside the scroll area.</summary>
        void Arrange(XamlRoot sender)
        {
            var viewport = WindowsDialogs.MeasureViewport(sender, maximumWidth: 520, minimumWidth: 64,
                minimumHeight: 64, maximumHeight: 650);
            dialog.Resources["ContentDialogMinWidth"] = viewport.StandardMinimumWidth;
            dialog.Resources["ContentDialogMaxWidth"] = viewport.OuterWidth;
            gallery.Width = Math.Max(1, viewport.ContentWidth);
            gallery.MaxHeight = viewport.ContentHeight;
            var available = Math.Max(1, gallery.Width - 24);
            var columns = Math.Clamp((int)(available / 132), 1, 3);
            foreach (GridViewItem item in gallery.Items)
            {
                item.Width = Math.Max(1, Math.Floor(available / columns) - 8);
            }
            Paint();
        }

        /// <summary>Refreshes the actual samples when the owner's contrast mode or theme changes.</summary>
        void Paint()
        {
            var contrast = accessibility.HighContrast;
            var dark = host.ActualTheme == ElementTheme.Dark;
            if (displayedMode == (contrast, dark)) { return; }
            displayedMode = (contrast, dark);
            note.Visibility = contrast ? Visibility.Visible : Visibility.Collapsed;
            note.Text = contrast ? T("Windows contrast themes use a solid reading surface.") : "";
            var systemColors = new UISettings();
            var systemBackground = systemColors.GetColorValue(UIColorType.Background);
            var markBackground = contrast ? new SolidColorBrush(systemColors.GetColorValue(UIColorType.Foreground))
                : (Brush)Application.Current.Resources["FocusDialogActionBrush"];
            var markForeground = contrast ? new SolidColorBrush(systemBackground)
                : (Brush)Application.Current.Resources["FocusDialogActionTextBrush"];
            foreach (GridViewItem item in gallery.Items)
            {
                if (item.Content is WindowsPaperSwatchTile tile)
                {
                    tile.ApplyAppearance(contrast, dark, systemBackground, markBackground, markForeground);
                    tile.SetSelected(item.IsSelected);
                }
            }
        }

        /// <summary>Applies a changed system contrast preference on the owning UI thread.</summary>
        void ContrastChanged(AccessibilitySettings sender, object args) => dialog.DispatcherQueue.TryEnqueue(Paint);

        /// <summary>Keeps the native gallery in the same light or dark mode as the reader.</summary>
        void ThemeChanged(FrameworkElement sender, object args) => Paint();

        using var resize = WindowsDialogs.TrackResize(root, Arrange);
        host.ActualThemeChanged += ThemeChanged;
        var tracksContrast = false;
        try
        {
            accessibility.HighContrastChanged += ContrastChanged;
            tracksContrast = true;
        }
        catch (System.Runtime.InteropServices.COMException error) when (error.HResult == unchecked((int)0x80070490))
        {
            // Some desktops expose only the current contrast setting. Arrange reads it again on every root change.
        }
        using var closing = token.Register(() => dialog.DispatcherQueue.TryEnqueue(dialog.Hide));
        try
        {
            var result = await WindowsDialogs.ShowAsync(dialog);
            return result == ContentDialogResult.Primary && gallery.SelectedItem is GridViewItem selected ? (string)selected.Tag : null;
        }
        finally
        {
            host.ActualThemeChanged -= ThemeChanged;
            if (tracksContrast) { accessibility.HighContrastChanged -= ContrastChanged; }
        }
    }

    /// <summary>Builds one keyboard-selectable item with the material's sample, accessible name and label.</summary>
    private static GridViewItem Sample(string id, string label)
    {
        var item = new GridViewItem
        {
            Tag = id, Content = new WindowsPaperSwatchTile(id, label), Padding = new Thickness(8), Margin = new Thickness(2),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top
        };
        AutomationProperties.SetName(item, label);
        AutomationProperties.SetAutomationId(item, $"PaperChoice-{id}");
        ToolTipService.SetToolTip(item, label);
        return item;
    }
}
