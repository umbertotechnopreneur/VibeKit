using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using global::Windows.Graphics;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private const int MinimumWidth = 300;
    private const int LargerWidgetPercent = 15;
    private const double TileSpacing = 8;
    private const double MinimumAutoFitZoom = .8;
    private readonly Grid widgetBody = new() { Padding = new(8) };
    private readonly StackPanel widgetActions = new()
    {
        Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Spacing = 2
    };
    private readonly StackPanel usageActions = new()
    {
        Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Top, Spacing = 2
    };
    private int costAreaPixels, costExpansionPixels;
    private (int ExpandedY, int SummaryY)? costAnchor;

    private int SummaryY(int y) => costAnchor is { } anchor && anchor.ExpandedY == y ? anchor.SummaryY : y;
    private readonly Grid layout = new();
    private readonly Viewbox layoutView = new() { VerticalAlignment = VerticalAlignment.Top };
    private readonly ScrollViewer viewport = new()
    {
        Margin = new(0, 0, TileSpacing, 0),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private Module[] modules = [];
    private IWidgetTile[] visibleTiles = [];
    private string? appliedLabelFont;
    private bool layoutQueued;
    private bool fitHeight = true;
    private bool autoSizing;
    private SizeInt32? requestedSize;
    private SizeInt32? expandedSize;

    private sealed record Module(string Key, string Label, string Description, IWidgetTile Tile);

    private void BuildResponsiveLayout()
    {
        modules =
        [
            new("five-hour", "Five-hour quota left", "Percentage still available in the current 5-hour period.", fiveHour),
            new("five-reset", "Five-hour reset in", "Time until the 5-hour quota renews.", fiveReset),
            new("weekly", "Weekly quota left", "Percentage left in the current weekly period.", weekly),
            new("weekly-reset", "Weekly reset in", "Time until the weekly quota renews.", weeklyReset),
            new(WeeklyResetDateTile.FieldKey, WeeklyResetDateTile.FieldLabel,
                "Full date and time of the weekly reset in your chosen time zone.", weeklyResetDate),
            new("forecast", "Quota forecast", "How long your quota may last and whether it will run out before the next reset.", forecastMessage),
            new("credits", "Credits left", "Your current Codex credit balance.", credits),
            new(CreditPercentageTile.FieldKey, CreditPercentageTile.FieldLabel,
                CreditPercentageTile.FieldDescription, creditPercentage),
            new("vouchers", "Reset vouchers", "How many manual resets you have and when the next voucher expires.", vouchers)
        ];
        layout.Children.Add(strip);
        layoutView.Child = layout;
        viewport.Content = layoutView;
        viewport.IsHitTestVisible = false;
        viewport.ViewChanged += (_, _) => QueueLayout();
        widgetBody.RowDefinitions.Add(new());
        widgetBody.RowDefinitions.Add(new() { Height = GridLength.Auto });
        widgetBody.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        widgetBody.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        widgetBody.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        widgetBody.Children.Add(viewport);
        usageActions.Children.Add(WidgetAction(TokenHistoryWindow.CreatePulse(historyInk),
            "Token history", "OpenTokenHistory", ShowTokenHistory));
        usageActions.Children.Add(WidgetAction(SourcesIcon(),
            "Token sources", "OpenTokenSources", ShowCounterDetails));
        BuildReorderControls();
        widgetActions.Children.Add(usageActions);
        widgetActions.Children.Add(reorderButton);
        Grid.SetColumn(widgetActions, 1);
        widgetBody.Children.Add(widgetActions);
        Grid.SetColumn(menuButton, 2);
        widgetBody.Children.Add(menuButton);
    }

    private Button WidgetAction(UIElement icon, string label, string id, Action open)
    {
        var button = Button(icon, label);
        button.Width = 26;
        button.Height = menuButton.Height;
        button.MinHeight = 0;
        button.Padding = new(0);
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => open();
        return button;
    }

    private IEnumerable<Module> OrderedModules()
    {
        var byKey = modules.ToDictionary(module => module.Key);
        var order = settings.FieldOrder ?? [];
        bool hasCreditPercentagePosition = order.Contains(CreditPercentageTile.FieldKey);
        bool hasResetDatePosition = order.Contains(WeeklyResetDateTile.FieldKey);
        foreach (var savedKey in order)
        {
            // Preserve a merged field's previous position when an older list only
            // contains the retired key. Explicit positions always take priority.
            var key = savedKey switch
            {
                "estimate" or "detail-estimate" when !order.Contains("forecast") => "forecast",
                "first-reset" when !order.Contains("vouchers") => "vouchers",
                _ => savedKey
            };
            if (key is null || !byKey.Remove(key, out var module)) continue;
            yield return module;
            if (key == "weekly-reset" && !hasResetDatePosition && byKey.Remove(WeeklyResetDateTile.FieldKey, out var resetDate))
                yield return resetDate;
            if (key == "credits" && !hasCreditPercentagePosition && byKey.Remove(CreditPercentageTile.FieldKey, out var percentageModule))
                yield return percentageModule;
        }
        foreach (var module in modules)
            if (byKey.ContainsKey(module.Key)) yield return module;
    }

    private bool ModuleEnabled(string key) => key switch
    {
        "credits" => settings.ShowCredits,
        "forecast" => (settings.ShowEstimatedTime || settings.EnableDetailsBar) &&
            !(settings.HiddenFields ?? []).Contains(key),
        CreditPercentageTile.FieldKey => settings.CreditBudget is > 0 &&
            !(settings.HiddenFields ?? []).Contains(key),
        "vouchers" => settings.ShowAvailableResets,
        _ => !(settings.HiddenFields ?? []).Contains(key)
    };

    private void ApplySize()
    {
        var visible = OrderedModules().Where(module => ModuleEnabled(module.Key)).Select(module => module.Tile).ToArray();
        if (!visibleTiles.SequenceEqual(visible))
        {
            CancelFieldDrag();
            if (visible.Length != visibleTiles.Length) fitHeight = true;
            visibleTiles = visible;
            var children = strip.Children;
            for (int i = children.Count - 1; i >= 0; i--)
                if (!visible.Contains((IWidgetTile)children[i])) children.RemoveAt(i);
            for (int i = 0; i < visible.Length; i++)
            {
                var tile = (UIElement)visible[i];
                int current = children.IndexOf(tile);
                if (current == i) continue;
                if (current >= 0) children.RemoveAt(current);
                children.Insert(i, tile);
            }
            if (visible.Length < 2) SetReordering(false);
        }
        reorderButton.Visibility = visible.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (appliedLabelFont != settings.LabelFontFamily)
        {
            var name = LabelFonts.Resolve(settings.LabelFontFamily);
            var family = name is null ? null : new FontFamily(name);
            foreach (var module in modules)
            {
                var caption = module.Tile.Caption;
                if (family is null) caption.ClearValue(TextBlock.FontFamilyProperty);
                else caption.FontFamily = family;
            }
            appliedLabelFont = settings.LabelFontFamily;
        }
        foreach (var module in modules)
            module.Tile.SetLabelPosition(settings.LabelPosition);
        UpdateSnapshotMetrics();
        UpdateDetails(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        QueueLayout();
    }

    private void QueueLayout()
    {
        if (closed || !root.IsLoaded || layoutQueued) return;
        layoutQueued = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            layoutQueued = false;
            if (!closed) FitWindow();
        })) layoutQueued = false;
    }

    private void RequestWidgetFit(SizeInt32? restore = null)
    {
        fitHeight = true;
        requestedSize = restore;
        QueueLayout();
    }

    private void FitWindow()
    {
        double dpi = root.XamlRoot.RasterizationScale;
        var size = AppWindow.ClientSize;
        var outer = AppWindow.Size;
        int frameWidth = outer.Width - size.Width;
        int frameHeight = outer.Height - size.Height;
        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest)?.WorkArea;
        int maxWidth = workArea is { } display ? Math.Max(1, display.Width - frameWidth) : int.MaxValue;
        int maxHeight = workArea is { } screen ? Math.Max(1, screen.Height - frameHeight) : int.MaxValue;
        int dockClientWidth = 0;
        if (IsDocked)
        {
            if (!desktopAppBar!.TryGetMonitorBounds(out var monitor))
            {
                DockFailed("Windows could not find a display for the docked widget.");
                return;
            }
            maxWidth = Math.Max(1, monitor.Width - frameWidth);
            maxHeight = Math.Max(1, monitor.Height - frameHeight);
            dockClientWidth = DockedVertically
                ? Math.Clamp((int)Math.Ceiling(340 * dpi), 1, maxWidth)
                : Math.Clamp((dockBounds?.Width ?? monitor.Width) - frameWidth, 1, maxWidth);
        }
        bool compact = IsCompact && !DockedVertically;
        widgetBody.VerticalAlignment = DockedVertically ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        layoutView.VerticalAlignment = VerticalAlignment.Center;
        viewport.VerticalContentAlignment = VerticalAlignment.Center;
        var restore = requestedSize;
        bool resizeHeight = fitHeight;
        requestedSize = null;
        fitHeight = false;

        var tiles = visibleTiles;
        widgetActions.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        double toolbarHeight = Math.Max(widgetActions.DesiredSize.Height, menuButton.Height);
        double fixedWidth = widgetBody.Padding.Left + widgetBody.Padding.Right + viewport.Margin.Right
            + widgetActions.DesiredSize.Width + menuButton.Margin.Left + MenuButtonWidth;
        double gaps = Math.Max(0, tiles.Length - 1) * TileSpacing;
        double minimumTileWidth = tiles.Sum(tile => tile.MinimumTileWidth);
        double preferredWidth = tiles.Sum(tile => tile.PreferredWidth);
        int clientWidth = IsDocked ? dockClientWidth : restore?.Width ?? size.Width;
        if (autoSizing && !IsDocked && !restore.HasValue)
        {
            double scale = settings.BigSize ? 1 + LargerWidgetPercent / 100d : 1;
            double target = compact ? gaps + Math.Max(minimumTileWidth, preferredWidth * .6)
                : strip.WidthForTwoRows(tiles, preferred: true);
            clientWidth = Math.Min(maxWidth, (int)Math.Ceiling(Math.Max(MinimumWidth, fixedWidth + target * scale) * dpi));
        }
        double zoom = settings.BigSize && clientWidth >= 375 * dpi ? 1 + LargerWidgetPercent / 100d : 1;
        double minimumWidth = compact
            ? Math.Max(MinimumWidth, fixedWidth + (gaps + Math.Max(minimumTileWidth, preferredWidth * .6)) * zoom)
            : MinimumWidth;
        int minimum = IsDocked ? 1 : Math.Min(maxWidth, (int)Math.Ceiling(minimumWidth * dpi));
        if (!IsDocked)
        {
            clientWidth = Math.Max(minimum, clientWidth);
            if (resizeHeight || restore.HasValue)
                clientWidth = Math.Min(clientWidth, maxWidth);
        }
        double contentWidth = Math.Max(1, clientWidth / dpi - fixedWidth);
        if (compact && tiles.Length > 0)
            zoom = Math.Min(zoom, contentWidth / (gaps + minimumTileWidth));
        else if (!IsDocked && tiles.Length > 2)
        {
            // Keep two rows within the current width when the faces remain readable.
            double twoRowZoom = contentWidth / strip.WidthForTwoRows(tiles, preferred: false);
            if (twoRowZoom >= MinimumAutoFitZoom)
                zoom = Math.Min(zoom, twoRowZoom);
        }
        double insets = widgetBody.Padding.Top + widgetBody.Padding.Bottom;
        // Choose breaks from the unscaled viewport, independent of counters and captions.
        // When height constrains the Viewbox, fit the rows to its full logical width too.
        int rows = strip.PlanRows(tiles, contentWidth / zoom, compact);
        double rowHeight = FlipTile.FaceHeight + (settings.LabelPosition == "hidden" ? 0 : 23);
        double rowsHeight = rows * rowHeight + Math.Max(0, rows - 1) * TileSpacing;
        int heightLimit = DockedVertically && dockBounds is { } dock ? dock.Height - frameHeight : maxHeight;
        double costHeight = FitModelCosts(clientWidth / dpi - widgetBody.Padding.Left - widgetBody.Padding.Right,
            heightLimit / dpi - insets - Math.Max(toolbarHeight, rowsHeight * zoom), dpi);
        insets += costHeight;
        int nextArea = (int)Math.Ceiling(costHeight * dpi);
        int delta = costAreaPixels == 0 ? 0 : nextArea - costAreaPixels;
        costAreaPixels = IsDocked ? 0 : nextArea;
        // Add only the difference when changing cost views. Preserve the user's roller scale.
        int adjustedHeight = delta == 0 ? size.Height : Math.Clamp(size.Height + delta, 1, maxHeight);
        int availableHeight = IsDocked || resizeHeight ? heightLimit : adjustedHeight;
        if (rows > 0 && !autoSizing && !resizeHeight && !IsDocked)
            zoom = Math.Min(zoom, Math.Max(.5, (availableHeight / dpi - insets) / rowsHeight));
        double width = contentWidth / zoom;
        double tileWidth = Math.Max(FlipTile.MinimumWidth, width);
        strip.FitRows(tiles, tileWidth);
        layout.Width = width;
        strip.Measure(new(tileWidth, double.PositiveInfinity));
        double stripHeight = strip.DesiredSize.Height;
        layout.Height = stripHeight;
        layoutView.Width = contentWidth;
        double naturalHeight = stripHeight * zoom;
        double widgetHeight = Math.Max(naturalHeight, toolbarHeight) + insets;
        if (autoSizing && !IsDocked && Math.Ceiling(widgetHeight * dpi) > maxHeight && clientWidth < maxWidth)
        {
            requestedSize = new SizeInt32(Math.Min(maxWidth, clientWidth + Math.Max(1, (int)Math.Ceiling(64 * dpi))), 0);
            fitHeight = true;
            FitWindow();
            return;
        }
        autoSizing = false;
        layoutView.Height = Math.Min(naturalHeight, Math.Max(1, availableHeight / dpi - insets));
        int minHeight = Math.Min(maxHeight, (int)Math.Ceiling((toolbarHeight + insets) * dpi));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            if (presenter.PreferredMinimumWidth != minimum + frameWidth)
                presenter.PreferredMinimumWidth = minimum + frameWidth;
            if (presenter.PreferredMinimumHeight != minHeight + frameHeight)
                presenter.PreferredMinimumHeight = minHeight + frameHeight;
        }
        if (IsDocked)
        {
            int thickness = DockedVertically
                ? clientWidth + frameWidth
                : Math.Clamp((int)Math.Ceiling(widgetHeight * dpi), minHeight, maxHeight) + frameHeight;
            if (ApplyDockBounds(thickness))
            {
                root.UpdateLayout();
                UpdateDragRegions();
            }
            return;
        }
        // Saved floating and non-compact sizes always describe the summary view.
        int restoredHeight = restore is { Height: > 0 } saved ? saved.Height + costExpansionPixels : 0;
        int desiredHeight = resizeHeight
            ? Math.Min(maxHeight, Math.Max(restoredHeight, (int)Math.Ceiling(widgetHeight * dpi)))
            : adjustedHeight;
        desiredHeight = Math.Max(minHeight, desiredHeight);
        var position = AppWindow.Position;
        int summaryY = SummaryY(position.Y);
        int x = position.X, y = summaryY;
        if ((resizeHeight || y != position.Y || clientWidth != size.Width || desiredHeight != size.Height) && workArea is { } area)
        {
            y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Y + area.Height - desiredHeight - frameHeight));
            x = Math.Clamp(x, area.X, Math.Max(area.X, area.X + area.Width - clientWidth - frameWidth));
        }
        costAnchor = costsExpanded && y != summaryY ? (y, summaryY) : null;
        if (size.Height != desiredHeight || size.Width != clientWidth || x != position.X || y != position.Y)
            AppWindow.MoveAndResize(new(x, y, clientWidth + frameWidth, desiredHeight + frameHeight));
        root.UpdateLayout();
        UpdateDragRegions();
    }

    private void AutoSizeWidget()
    {
        if (IsDocked) return;
        autoSizing = true;
        RequestWidgetFit();
    }

    private void UpdateDragRegions()
    {
        if (!root.IsLoaded || root.ActualWidth <= 0 || root.ActualHeight <= 0) return;
        if (IsDocked || reordering)
        {
            nonClientInput?.SetRegionRects(NonClientRegionKind.Caption, []);
            return;
        }
        double dpi = root.XamlRoot.RasterizationScale;
        int width = (int)Math.Round(root.ActualWidth * dpi), height = (int)Math.Round(root.ActualHeight * dpi);
        var caption = new List<RectInt32> { new(0, 0, width, height) };
        FrameworkElement[] controls = costsExpanded
            ? [menuButton, usageActions, reorderButton, collapseCosts, costScroll, costTableRates]
            : [menuButton, usageActions, reorderButton, costSelector, allModels, costSummaryRates];
        foreach (var control in controls)
        {
            if (control.Visibility != Visibility.Visible) continue;
            var rect = control.TransformToVisual(root).TransformBounds(new(0, 0, control.ActualWidth, control.ActualHeight));
            Exclude((int)Math.Floor(rect.Left * dpi), (int)Math.Floor(rect.Top * dpi),
                (int)Math.Ceiling(rect.Right * dpi), (int)Math.Ceiling(rect.Bottom * dpi));
        }
        nonClientInput ??= InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        nonClientInput.SetRegionRects(NonClientRegionKind.Caption, caption.ToArray());

        void Exclude(int left, int top, int right, int bottom)
        {
            var remaining = new List<RectInt32>();
            foreach (var box in caption)
            {
                int x2 = box.X + box.Width, y2 = box.Y + box.Height;
                int l = Math.Max(left, box.X), t = Math.Max(top, box.Y);
                int r = Math.Min(right, x2), b = Math.Min(bottom, y2);
                if (l >= r || t >= b) { remaining.Add(box); continue; }
                Add(box.X, box.Y, x2, t);
                Add(box.X, b, x2, y2);
                Add(box.X, t, l, b);
                Add(r, t, x2, b);
            }
            caption = remaining;

            void Add(int x, int y, int endX, int endY)
            {
                if (x < endX && y < endY) remaining.Add(new(x, y, endX - x, endY - y));
            }
        }
    }

    private void ApplyTopmost()
    {
        if (!IsDocked && AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsAlwaysOnTop = settings.AlwaysOnTop;
        SyncOwnedWindowZOrder(settingsWindow);
        SyncOwnedWindowZOrder(activeDialog);
        RefreshMenuState();
    }

}
