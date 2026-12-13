using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Tools.Widgets;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private const string ModelCostsTitle = "Model cost comparison";
    private const decimal SolBaseline = 1m;
    private static readonly SolidColorBrush CostText = new(Rgb(0xFFF0DB));
    private static readonly SolidColorBrush Copper = new(Rgb(0xA46A43));
    private const double PanelInset = 10;
    private sealed record ModelCost(string Model, decimal Multiplier, string? Kind = null,
        decimal? OtherMultiplier = null, string? OtherKind = null)
    {
        public decimal HighestMultiplier => Math.Max(Multiplier, OtherMultiplier ?? Multiplier);
    }

    // Standard speed. The supplied comparison expresses costs in units of GPT-6.2 Sol.
    // Update this date with the comparison data, independently of the application version.
    private static readonly DateOnly StandardCostsUpdated = new(2026, 12, 13);
    private static readonly ModelCost[] StandardCosts =
    [
        new("GPT-6 Luna", .05m / SolBaseline),
        new("GPT-6.1 Terra", .5m / SolBaseline),
        new("GPT-6.2 Sol", SolBaseline / SolBaseline),
        new("GPT-6.1 Sol", 1m / SolBaseline),
        new("GPT-6 Sol", 1m / SolBaseline, "Uncached", 2m / SolBaseline, "Cached input"),
        new("GPT-5.6 Terra", 1m / SolBaseline, "Input", 1.2m / SolBaseline, "Output"),
        new("GPT-5.6 Sol", 2.5m / SolBaseline, "Input", 3m / SolBaseline, "Output"),
        new("GPT-6.3 Astra", 4m / SolBaseline),
        new("GPT-6.2 Astra", 4m / SolBaseline),
        new("GPT-6 Astra", 5m / SolBaseline)
    ];

    private Window? modelCostsWindow;
    private ModelCostBubble? modelCostsBubble;
    private Button modelCostsTab = null!;
    private FontIcon modelCostsChevron = null!;
    private Storyboard? modelCostsTransition;
    private bool modelCostsClosing;
    private bool modelCostsBelow;

    private void BuildModelCostsTab()
    {
        modelCostsChevron = new FontIcon { Glyph = "\uE70D", FontSize = 11, Foreground = SecondaryText };
        modelCostsTab = Button(modelCostsChevron, "Show model cost comparison");
        modelCostsTab.Width = 44;
        modelCostsTab.Height = 17;
        modelCostsTab.MinWidth = modelCostsTab.MinHeight = 0;
        modelCostsTab.Padding = new(0);
        modelCostsTab.HorizontalAlignment = HorizontalAlignment.Center;
        modelCostsTab.VerticalAlignment = VerticalAlignment.Bottom;
        modelCostsTab.CornerRadius = new(5, 5, 0, 0);
        modelCostsTab.BorderThickness = new(1, 1, 1, 0);
        UpdateModelCostsTab(false);
        AutomationProperties.SetAutomationId(modelCostsTab, "ModelCostComparisonTab");
        modelCostsTab.Click += (_, _) =>
        {
            if (modelCostsWindow is null) ShowModelCosts();
            else DismissModelCosts();
        };
        root.Children.Add(modelCostsTab);
    }

    private void UpdateModelCostsTab(bool open)
    {
        modelCostsChevron.Glyph = open ? "\uE70E" : "\uE70D";
        modelCostsTab.Background = new SolidColorBrush(open
            ? ColorHelper.FromArgb(225, 53, 32, 22) : ColorHelper.FromArgb(38, 123, 129, 140));
        modelCostsChevron.Foreground = open ? CostText : SecondaryText;
        modelCostsTab.BorderBrush = open ? Copper : new SolidColorBrush(ColorHelper.FromArgb(90, 126, 125, 128));
        string label = open ? "Hide model cost comparison" : "Show model cost comparison";
        AutomationProperties.SetName(modelCostsTab, label);
        ToolTipService.SetToolTip(modelCostsTab, label);
    }

    private void ShowModelCosts()
    {
        if (closed || exitPending || activeDialog is not null || root.XamlRoot is null) return;
        if (modelCostsWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var window = new Window { Title = ModelCostsTitle };
        var surface = new Grid { RequestedTheme = ElementTheme.Dark, Padding = new(PanelInset) };
        var bubble = new ModelCostBubble(surface);
        var board = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        board.RowDefinitions.Add(new() { Height = GridLength.Auto });
        board.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        board.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new Grid();
        var rows = new StackPanel();
        var footer = new Grid();
        footer.Children.Add(CreateVibeWareSiteButton());
        var scroll = new ScrollViewer
        {
            Content = rows, IsTabStop = true, HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AutomationProperties.SetName(scroll, ModelCostsTitle);
        AutomationProperties.SetHelpText(scroll, "Sorted by highest multiplier. Press Escape to close.");
        Grid.SetRow(scroll, 1);
        Grid.SetRow(footer, 2);
        board.Children.Add(header);
        board.Children.Add(scroll);
        board.Children.Add(footer);
        // Keep the header and date fixed vertically. On narrow displays pan the whole board together.
        surface.Children.Add(new ScrollViewer
        {
            Content = board, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Stretch
        });

        double renderedScale = 0;
        void RenderBoard(double scale)
        {
            if (scale <= 0 || scale == renderedScale) return;
            renderedScale = scale;
            var matrix = new NixieMatrix(scale, MetricFont);
            const string reference = "GPT-6.2 SOL = 1× · STANDARD";
            var title = matrix.Row(ModelCostsTitle + ". " + reference, ModelCostsTitle);
            matrix.Caption(title, reference, 23, 16, 17);
            header.Children.Clear();
            header.Children.Add(title);
            rows.Children.Clear();
            foreach (var cost in StandardCosts.OrderByDescending(cost => cost.HighestMultiplier))
                rows.Children.Add(CreateCostRow(cost, matrix));
            string updated = "LAST UPDATED " + StandardCostsUpdated.ToString("dd MMM yyyy", CultureInfo.InvariantCulture).ToUpperInvariant();
            var date = matrix.Row(updated, "");
            matrix.Caption(date, updated, 23, 14, 16, TextAlignment.Right);
            if (footer.Children.Count > 1) footer.Children.RemoveAt(0);
            footer.Children.Insert(0, date);
        }
        RenderBoard(root.XamlRoot.RasterizationScale);
        surface.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != global::Windows.System.VirtualKey.Escape) return;
            args.Handled = true;
            DismissModelCosts();
        };

        window.Content = bubble.Root;
        window.AppWindow.IsShownInSwitchers = false;
        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsMinimizable = presenter.IsMaximizable = presenter.IsResizable = false;
        }
        nint popupHandle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        SetWindowLongPtr(popupHandle, -8,
            WinRT.Interop.WindowNative.GetWindowHandle(this));
        ModelCostBubble.RemoveSystemFrame(popupHandle);
        modelCostsWindow = window;
        modelCostsBubble = bubble;
        UpdateModelCostsTab(true);
        AppWindow.Changed += MoveModelCostsWithWidget;
        root.SizeChanged += ModelCostsAnchorChanged;
        var ownerRoot = root.XamlRoot;
        ownerRoot.Changed += OwnerScaleChanged;
        void OwnerScaleChanged(XamlRoot sender, XamlRootChangedEventArgs args) => PositionModelCosts();
        void PopupScaleChanged(XamlRoot sender, XamlRootChangedEventArgs args) =>
            RenderBoard(sender.RasterizationScale);
        XamlRoot? popupRoot = null;
        window.Closed += (_, _) =>
        {
            AppWindow.Changed -= MoveModelCostsWithWidget;
            root.SizeChanged -= ModelCostsAnchorChanged;
            ownerRoot.Changed -= OwnerScaleChanged;
            if (popupRoot is not null) popupRoot.Changed -= PopupScaleChanged;
            modelCostsTransition?.Stop();
            modelCostsTransition = null;
            modelCostsClosing = false;
            modelCostsWindow = null;
            modelCostsBubble = null;
            UpdateModelCostsTab(false);
        };
        PositionModelCosts();
        bool animate = systemSettings.AnimationsEnabled;
        if (animate) surface.Opacity = 0;
        surface.Loaded += (_, _) =>
        {
            if (modelCostsWindow != window || modelCostsClosing || popupRoot is not null) return;
            PositionModelCosts(forceShape: true);
            popupRoot = surface.XamlRoot;
            popupRoot.Changed += PopupScaleChanged;
            RenderBoard(popupRoot.RasterizationScale);
            if (animate) AnimateModelCosts(window, surface, opening: true);
            scroll.Focus(FocusState.Programmatic);
        };
        window.Activate();
    }

    private static Button CreateVibeWareSiteButton()
    {
        const double iconSize = 24;
        // Frame the floppy-disk mark from the existing artwork, above the wordmark.
        var mark = new Canvas
        {
            Width = iconSize, Height = iconSize,
            Clip = new RectangleGeometry { Rect = new(0, 0, iconSize, iconSize) }
        };
        var image = new Image
        {
            Width = 49, Height = 49,
            Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Branding", "VibeWare.png")))
        };
        Canvas.SetLeft(image, (iconSize - image.Width) / 2);
        Canvas.SetTop(image, -7.4);
        mark.Children.Add(image);

        var link = Button(mark, "Visit the VibeWare website");
        link.Margin = new(0, 0, 3, 0);
        link.Padding = new(4);
        link.HorizontalAlignment = HorizontalAlignment.Right;
        link.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(link, "VibeWareWebsite");
        link.Click += (_, _) => OpenLink(WidgetAbout.Website);
        return link;
    }

    private void DismissModelCosts()
    {
        if (modelCostsWindow is not { } window || modelCostsBubble is not { } bubble || modelCostsClosing) return;
        modelCostsClosing = true;
        if (systemSettings.AnimationsEnabled)
            AnimateModelCosts(window, bubble.Body, opening: false);
        else
            window.Close();
    }

    private void AnimateModelCosts(Window window, Grid frame, bool opening)
    {
        var translation = frame.RenderTransform as TranslateTransform ?? new TranslateTransform();
        double offset = modelCostsBelow ? -16 : 16;
        double fromY = opening ? offset : translation.Y;
        double fromOpacity = opening ? 0 : frame.Opacity;
        modelCostsTransition?.Stop();
        frame.RenderTransform = translation;
        frame.Opacity = fromOpacity;
        translation.Y = fromY;

        var transition = new Storyboard();
        Add(frame, nameof(Grid.Opacity), fromOpacity, opening ? 1 : 0);
        Add(translation, nameof(TranslateTransform.Y), fromY, opening ? 0 : offset);
        transition.Completed += (_, _) =>
        {
            if (modelCostsTransition != transition) return;
            modelCostsTransition = null;
            frame.Opacity = opening ? 1 : 0;
            translation.Y = opening ? 0 : offset;
            transition.Stop();
            if (!opening) window.Close();
        };
        modelCostsTransition = transition;
        transition.Begin();

        void Add(DependencyObject target, string property, double from, double to)
        {
            var animation = new DoubleAnimation
            {
                From = from, To = to, Duration = TimeSpan.FromMilliseconds(opening ? 220 : 170),
                EasingFunction = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            transition.Children.Add(animation);
        }
    }

    private void MoveModelCostsWithWidget(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!AppWindow.IsVisible) modelCostsWindow?.Close();
        else if (args.DidPositionChange || args.DidSizeChange) PositionModelCosts();
    }

    private void ModelCostsAnchorChanged(object sender, SizeChangedEventArgs args) => PositionModelCosts();

    private void PositionModelCosts(bool forceShape = false)
    {
        if (modelCostsWindow is not { } window || modelCostsBubble is not { } bubble || root.XamlRoot is null) return;
        SyncOwnedWindowZOrder(window);

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        double scale = root.XamlRoot.RasterizationScale;
        var clientOrigin = new ScreenPoint();
        int center;
        int widgetTop;
        int widgetBottom;
        if (ClientToScreen(WinRT.Interop.WindowNative.GetWindowHandle(this), ref clientOrigin))
        {
            var anchor = modelCostsTab.TransformToVisual(root).TransformPoint(new(modelCostsTab.ActualWidth / 2, 0));
            center = clientOrigin.X + (int)Math.Round(anchor.X * scale);
            widgetTop = clientOrigin.Y;
            widgetBottom = widgetTop + (int)Math.Round(root.ActualHeight * scale);
        }
        else
        {
            var origin = AppWindow.Position;
            var size = AppWindow.Size;
            center = origin.X + size.Width / 2;
            widgetTop = origin.Y;
            widgetBottom = origin.Y + size.Height;
        }
        int gap = (int)Math.Round(2 * scale);
        int density = NixieMatrix.Density(scale);
        int padding = 2 * (int)Math.Ceiling((PanelInset + 2) * scale);
        int width = Math.Min(NixieMatrix.WidthPixels(density) + padding, area.Width);
        int bodyHeight = (StandardCosts.Length + 2) * NixieMatrix.RowPixels(density);
        int desiredHeight = Math.Min(bodyHeight + padding + (int)Math.Ceiling(ModelCostBubble.PointerHeight * scale), area.Height);
        int bottom = area.Y + area.Height;
        int below = Math.Clamp(widgetBottom + gap, area.Y, bottom);
        int above = Math.Clamp(widgetTop - gap, area.Y, bottom);
        int belowSpace = bottom - below;
        int aboveSpace = above - area.Y;
        bool placeBelow = belowSpace >= desiredHeight || belowSpace >= aboveSpace;
        modelCostsBelow = placeBelow;
        int height = Math.Min(desiredHeight, placeBelow ? belowSpace : aboveSpace);
        if (height < 150 * scale) height = desiredHeight;
        int x = Math.Clamp(center - width / 2, area.X, area.X + area.Width - width);
        int y = Math.Clamp(placeBelow ? below : above - height, area.Y, bottom - height);
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var position = window.AppWindow.Position;
        var sizeNow = window.AppWindow.Size;
        if (position.X != x || position.Y != y || sizeNow.Width != width || sizeNow.Height != height)
        {
            const uint noZOrderOrActivation = 0x0004 | 0x0010;
            if (!SetWindowPos(hwnd, 0, x, y, width, height, noZOrderOrActivation))
                window.AppWindow.MoveAndResize(new(x, y, width, height));
        }
        bubble.Place(hwnd, width, height, center - x, scale, placeBelow, forceShape);
    }

    private static Grid CreateCostRow(ModelCost cost, NixieMatrix matrix)
    {
        var format = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator == ","
            ? CultureInfo.CurrentCulture : CultureInfo.InvariantCulture;
        string Price(decimal value) => value.ToString("0.##", format) + "×";
        string first = Price(cost.Multiplier);
        string? second = cost.OtherMultiplier is { } other ? Price(other) : null;
        string description = $"{cost.Model} {first} {cost.Kind}";
        if (second is not null) description += $" / {second} {cost.OtherKind}";
        var row = matrix.Row(description, cost.Model, first, second);
        if (second is not null)
        {
            int labelStart = NixieMatrix.PriceColumn + NixieMatrix.PriceCells(first);
            int otherStart = NixieMatrix.SecondPriceColumn + NixieMatrix.PriceCells(second);
            matrix.Caption(row, cost.Kind == "Input" ? "IN" : "UNCACHED", labelStart, 25 - labelStart);
            matrix.Caption(row, "/", 25, 2);
            bool output = cost.OtherKind == "Output";
            matrix.Caption(row, output ? "OUT" : "CACHED IN", otherStart, output ? 4 : 7);
        }
        return row;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref uint value, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref ScreenPoint point);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
