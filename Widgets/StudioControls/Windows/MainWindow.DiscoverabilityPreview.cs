using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private async Task VerifyDiscoverabilityUiAsync()
    {
        if (!UiSmoke.Enabled) throw new InvalidOperationException("Isolated verification required.");
        var tabs = root.Children.OfType<TabView>().Single();
        var previousSize = AppWindow.ClientSize;
        var palette = (Grid)((Expander)paletteSurface.Content).Content;
        var comparison = (Button)palette.Children[6];
        var tooltip = (ToolTip)ToolTipService.GetToolTip(comparison);
        var tooltipLayout = (Grid)tooltip.Content;
        var labels = ((StackPanel)tooltipLayout.Children[1]).Children.OfType<TextBlock>().ToArray();
        var comparisonScene = StudioCatalog.Default.Scenes.Single(scene => scene.Name == "Comparison A-B");
        string previousLanguage = localization.Language;
        string originalTheme = settings.Theme;
        var translations = StudioTranslations.LoadDefault();
        foreach (UiLanguage language in StudioTranslations.Languages)
        {
            localization.Language = language.Code;
            if (tooltipLayout.Children[0] is not FontIcon ||
                !labels.Select(label => label.Text).SequenceEqual(
                    new[] { comparisonScene.Title, SceneStyles[6].Subtitle, comparisonScene.Description, ActionDescriptions["Add scene"] }
                        .Select(text => translations.Text(text, language.Code))) ||
                !Equals(ToolTipService.GetToolTip(connect), translations.Text(ActionDescriptions["Connect"], language.Code)))
                throw new InvalidOperationException("Scene and action tooltips must use the current language.");
        }

        int previousSelection = languageSelector.SelectedIndex;
        languageSelector.SelectedIndex = 1;
        SelectTheme("Light", persist: false);
        try
        {
            double scale = root.XamlRoot.RasterizationScale;
            AppWindow.ResizeClient(new((int)(520 * scale), (int)(780 * scale)));
            for (int index = 0; index < tabs.TabItems.Count; index++)
            {
                tabs.SelectedIndex = index;
                languageSelector.SelectedIndex = index == 1 ? 4 : index == 2 ? 0 : 1;
                await Task.Delay(180);
                root.UpdateLayout();
                var item = (TabViewItem)tabs.TabItems[index];
                var scroll = (ScrollViewer)item.Content;
                if (scroll.ScrollableWidth > 1)
                    throw new InvalidOperationException($"Tab still scrolls horizontally at 520 DIPs: {item.Header}.");
                if (UiSmoke.PreviewDirectory is { } previews && index is 1 or 2 or 3)
                    await SaveElementAsync(root, previews, $"tab-compact-{index}.png");
            }
            if (UiSmoke.PreviewDirectory is { } directory)
            {
                ((Expander)paletteSurface.Content).IsExpanded = true;
                await Task.Delay(180);
                ((ScrollViewer)((TabViewItem)tabs.TabItems[^1]).Content).ScrollToVerticalOffset(paletteSurface.TransformToVisual(root).TransformPoint(new(0, 0)).Y);
                await Task.Delay(180);
                ToolTipService.SetPlacementTarget(comparison, comparison);
                tooltip.IsOpen = true;
                try
                {
                    await UiSmoke.WaitForAsync(() => tooltip.ActualWidth > 30);
                    if (tooltipLayout.ActualWidth < 24 || labels.Any(label => label.ActualHeight < 8))
                        throw new InvalidOperationException("The scene tooltip did not lay out all its fields.");
                }
                finally { tooltip.IsOpen = false; }
            }
        }
        finally
        {
            AppWindow.ResizeClient(previousSize);
            SelectTheme(originalTheme, persist: false);
            languageSelector.SelectedIndex = previousSelection;
            localization.Language = previousLanguage;
        }
    }

    private async Task VerifyDeckExchangeAsync()
    {
        if (!UiSmoke.Enabled || LocalSettings.VerificationDirectory is null)
            throw new InvalidOperationException("Isolated deck verification required.");
        Directory.CreateDirectory(DeckDirectory);
        var connected = Path.Combine(DeckDirectory, "dock-v1");
        File.WriteAllText(connected, "D200H");
        settings.UseUlanziDeck = true;
        try
        {
            await UpdateDeckAsync();
            var first = JsonSerializer.Deserialize<DeckState>(File.ReadAllBytes(DeckStatePath), SettingsStore.JsonOptions);
            if (first is not { Version: 1, Running: true, Recording: false } ||
                deckEnabled.Visibility != Visibility.Visible)
                throw new InvalidOperationException("The rehearsal countdown was not shared with the connected deck.");
            var path = Path.Combine(DeckDirectory, "action-verify.json");
            void Send(long ticket) => File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(
                new DeckAction(deckInstance, deckRun, ticket, "add10"), SettingsStore.JsonOptions));
            Send(first.Ticket - 1);
            int before = player.RemainingSeconds;
            await UpdateDeckAsync();
            if (player.RemainingSeconds > before) throw new InvalidOperationException("A stale deck action extended the scene.");
            Send(first.Ticket);
            await UpdateDeckAsync();
            if (player.RemainingSeconds < before + 9 || File.Exists(path))
                throw new InvalidOperationException("The current deck action did not extend the scene exactly once.");
            File.Delete(connected);
            await UpdateDeckAsync();
            if (File.Exists(DeckStatePath) || deckEnabled.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("The deck stayed enabled after disconnecting.");
        }
        finally
        {
            settings.UseUlanziDeck = false;
            ClearDeckState();
        }
    }
}
