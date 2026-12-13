using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private Button reorderButton = null!;
    private readonly Dictionary<IWidgetTile, (Border Grip, Border Marker)> fieldControls = [];
    private bool reordering;
    private IWidgetTile? draggedField;
    private uint dragPointer;
    private Border? insertionMarker;

    private void BuildReorderControls()
    {
        reorderButton = Button("\uE8FD", "Reorder fields", SecondaryText);
        reorderButton.Width = ReorderButtonWidth;
        reorderButton.Height = menuButton.Height;
        reorderButton.MinHeight = 0;
        reorderButton.Padding = new(0);
        reorderButton.VerticalAlignment = VerticalAlignment.Top;
        reorderButton.Opacity = .75;
        AutomationProperties.SetAutomationId(reorderButton, "ReorderFields");
        reorderButton.Click += (_, _) => SetReordering(!reordering);

        foreach (var module in modules)
        {
            // Overlay the grip and insertion line on the existing two grid rows.
            // Neither participates in the calculation of counter widths or heights.
            var tile = (Grid)module.Tile;
            var grip = new Border
            {
                Child = new TextBlock { Text = "⠿", FontSize = 19, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                Background = new SolidColorBrush(Rgb(0x28323E)), BorderBrush = menuAccent,
                BorderThickness = new(1), CornerRadius = new(5), Width = 22, Height = 26,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Margin = new(3, 0, 0, 0), Visibility = Visibility.Collapsed, ManipulationMode = ManipulationModes.None
            };
            string hint = "Drag to move " + module.Label;
            ToolTipService.SetToolTip(grip, hint);
            AutomationProperties.SetName(grip, hint);
            var marker = new Border { Width = 3, Background = menuAccent, CornerRadius = new(1.5),
                Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            Grid.SetRowSpan(grip, 2);
            Grid.SetRowSpan(marker, 2);
            tile.Children.Add(grip);
            tile.Children.Add(marker);
            fieldControls[module.Tile] = (grip, marker);

            grip.PointerPressed += (_, args) =>
            {
                if (!reordering || draggedField is not null ||
                    !args.GetCurrentPoint(grip).Properties.IsLeftButtonPressed || !grip.CapturePointer(args.Pointer)) return;
                args.Handled = true;
                draggedField = module.Tile;
                dragPointer = args.Pointer.PointerId;
                tile.Opacity = .6;
            };
            grip.PointerMoved += (_, args) =>
            {
                if (draggedField != module.Tile || args.Pointer.PointerId != dragPointer) return;
                FieldInsertionIndex(args);
                args.Handled = true;
            };
            grip.PointerReleased += (_, args) =>
            {
                if (draggedField != module.Tile || args.Pointer.PointerId != dragPointer) return;
                args.Handled = true;
                int destination = FieldInsertionIndex(args);
                CancelFieldDrag();
                if (destination >= 0) MoveField(module.Tile, destination);
            };
            grip.PointerCanceled += (_, args) => { if (args.Pointer.PointerId == dragPointer) CancelFieldDrag(); };
            grip.PointerCaptureLost += (_, args) => { if (args.Pointer.PointerId == dragPointer) CancelFieldDrag(); };
        }
    }

    private void SetReordering(bool enabled)
    {
        if (reordering == enabled) return;
        CancelFieldDrag();
        reordering = enabled;
        viewport.IsHitTestVisible = enabled;
        foreach (var (grip, _) in fieldControls.Values)
            grip.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        var icon = (FontIcon)reorderButton.Content;
        icon.Glyph = enabled ? "\uE73E" : "\uE8FD";
        icon.Foreground = enabled ? menuAccent : SecondaryText;
        reorderButton.Opacity = enabled ? 1 : .75;
        string hint = enabled ? "Finish reordering (Esc)" : "Reorder fields";
        ToolTipService.SetToolTip(reorderButton, hint);
        AutomationProperties.SetName(reorderButton, hint);
        UpdateDragRegions();
    }

    private void CancelFieldDrag()
    {
        if (insertionMarker is not null) insertionMarker.Visibility = Visibility.Collapsed;
        insertionMarker = null;
        if (draggedField is not { } source) return;
        draggedField = null;
        ((Grid)source).Opacity = 1;
        fieldControls[source].Grip.ReleasePointerCaptures();
    }

    private int FieldInsertionIndex(PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(strip).Position;
        Border? marker = null;
        int index = -1;
        for (int i = 0; i < visibleTiles.Length; i++)
        {
            var tile = (Grid)visibleTiles[i];
            var bounds = tile.TransformToVisual(strip).TransformBounds(new(0, 0, tile.ActualWidth, tile.ActualHeight));
            const double margin = TileSpacing / 2;
            if (point.X < bounds.Left - margin || point.X > bounds.Right + margin ||
                point.Y < bounds.Top - margin || point.Y > bounds.Bottom + margin) continue;
            bool after = point.X > bounds.Left + bounds.Width / 2;
            index = i + (after ? 1 : 0);
            if (visibleTiles[i] == draggedField) break;
            marker = fieldControls[visibleTiles[i]].Marker;
            marker.HorizontalAlignment = after ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            break;
        }
        if (marker != insertionMarker)
        {
            if (insertionMarker is not null) insertionMarker.Visibility = Visibility.Collapsed;
            insertionMarker = marker;
            if (marker is not null) marker.Visibility = Visibility.Visible;
        }
        return index;
    }

    private void MoveField(IWidgetTile source, int destination)
    {
        var all = OrderedModules().ToArray();
        var visible = all.Where(module => ModuleEnabled(module.Key)).ToList();
        int from = visible.FindIndex(module => module.Tile == source);
        if (from < 0 || destination > visible.Count) return;
        if (from < destination) destination--;
        if (from == destination) return;
        var moved = visible[from];
        visible.RemoveAt(from);
        visible.Insert(destination, moved);
        // Keep disabled fields in their saved slots when rearranging the visible subset.
        int i = 0;
        var order = all.Select(module => ModuleEnabled(module.Key) ? visible[i++].Key : module.Key).ToArray();
        UpdateSettings(next => next.FieldOrder = order);
        refreshFieldList?.Invoke();
    }
}
