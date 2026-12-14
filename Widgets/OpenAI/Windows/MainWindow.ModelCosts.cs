using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private const string ModelCostsTitle = "Model cost comparison";
    private const decimal SolBaseline = 1m;
    private sealed record ModelCost(string Model, decimal Multiplier, string? Kind = null,
        decimal? OtherMultiplier = null, string? OtherKind = null)
    {
        public decimal HighestMultiplier => Math.Max(Multiplier, OtherMultiplier ?? Multiplier);
        public string Name => Model.ToUpperInvariant();
        public string First => Price(Multiplier);
        public string? Second => OtherMultiplier is { } value ? Price(value) : null;
        public string Description => Model + " " + First + (Second is null ? "" : $" {Kind}, {Second} {OtherKind}");

        private static string Price(decimal value)
        {
            var format = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator == ","
                ? CultureInfo.CurrentCulture : CultureInfo.InvariantCulture;
            return value.ToString("0.##", format) + "×";
        }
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

    private static readonly ModelCost[] OrderedCosts = StandardCosts.OrderByDescending(c => c.HighestMultiplier).ToArray();
    private static readonly int FirstSlots = OrderedCosts.Max(cost => cost.First.Length);
    private static readonly int SecondSlots = OrderedCosts.Max(cost => cost.Second?.Length ?? 0);
    private const string CostReference = "GPT-6.2 SOL = 1×";
    private static readonly string CostSource = FormattableString.Invariant(
        $"{CostReference} · Standard speed · Updated {StandardCostsUpdated:dd MMM yyyy}");
    private const double CostSeparatorHeight = 9;
    private readonly Grid modelCostArea = new() { Margin = new(6, 12, 6, 0) };
    private readonly Grid costSummary = new();
    private readonly TextBlock costTitle = CostLabel("Model cost", 16);
    private readonly HyperlinkButton costSummaryRates = OfficialModelRatesLink();
    private readonly FlipTile costRoller = new("Model", 240, 20, SecondaryText,
        sizingCharacters: OrderedCosts.Max(c => c.Name.Length), digitDelay: new FlipTile.DigitDelay(0, 85), fixedColumns: true);
    private readonly StackPanel costSelector = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly StackPanel selectedPrices = new() { Orientation = Orientation.Horizontal };
    private readonly Viewbox priceView = new() { StretchDirection = StretchDirection.DownOnly, Height = 37 };
    private readonly TextBlock allModelsLabel = CostLabel("All models", 16);
    private Button allModels = null!;
    private NixieReadouts? summaryTubes;
    private double summaryScale;
    private int costIndex = Math.Max(0, Array.FindIndex(OrderedCosts, c => c.Model == "GPT-5.6 Sol"));
    private bool costsExpanded;
    private readonly List<Image> summaryDigits = [], tableDigits = [];
    private long nextFlicker = Environment.TickCount64 + Random.Shared.Next(8_000, 28_000);

    private static TextBlock CostLabel(string text, double size, bool primary = false) => new()
    {
        Text = text, Foreground = primary ? PrimaryText : SecondaryText, FontSize = size,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap
    };

    private void BuildModelCosts()
    {
        // This row spans the two toolbar columns as well as the metric viewport.
        Grid.SetRow(modelCostArea, 1);
        Grid.SetColumnSpan(modelCostArea, 3);
        widgetBody.Children.Add(modelCostArea);
        modelCostArea.RowDefinitions.Add(new() { Height = GridLength.Auto });
        modelCostArea.RowDefinitions.Add(new() { Height = GridLength.Auto });
        modelCostArea.Children.Add(new Border
        {
            Height = 1, Background = SecondaryText, Opacity = .25, Margin = new(0, 0, 0, CostSeparatorHeight - 1)
        });
        Grid.SetRow(costSummary, 1);
        modelCostArea.Children.Add(costSummary);
        costSummary.RowDefinitions.Add(new() { Height = GridLength.Auto });
        costSummary.RowDefinitions.Add(new() { Height = GridLength.Auto });
        costSummary.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        costSummary.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        costSummary.ColumnDefinitions.Add(new());
        costSummary.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        costSummary.Children.Add(CostTitleWithRates(costTitle, costSummaryRates));

        costRoller.SetLabelPosition("hidden");
        costSelector.Children.Add(Arrow("\uE76B", "Previous model", -1));
        costSelector.Children.Add(costRoller);
        costSelector.Children.Add(Arrow("\uE76C", "Next model", 1));
        Grid.SetColumn(costSelector, 1);
        costSummary.Children.Add(costSelector);
        priceView.Child = selectedPrices;
        costSummary.Children.Add(priceView);

        allModels = CostDisclosure(allModelsLabel, false);
        Grid.SetColumn(allModels, 3);
        costSummary.Children.Add(allModels);
        BuildCostTableHeader();

        Button Arrow(string glyph, string name, int step)
        {
            var arrow = Button(glyph, name, PrimaryText);
            arrow.Padding = new(4);
            arrow.VerticalAlignment = VerticalAlignment.Center;
            arrow.Click += (_, _) => SelectCost((costIndex + step + OrderedCosts.Length) % OrderedCosts.Length);
            return arrow;
        }
    }

    private static StackPanel CostTitleWithRates(TextBlock heading, HyperlinkButton rates) =>
        new() { Orientation = Orientation.Horizontal, Spacing = 12, Children = { heading, rates } };

    // Reserve the roller, prices and disclosure first. The full link is always available in the menu.
    private static double FitRatesLink(HyperlinkButton link, double space)
    {
        bool full = space >= 170;
        link.Visibility = space >= 78 ? Visibility.Visible : Visibility.Collapsed;
        string caption = full ? "Official model rates ↗" : "Rates ↗";
        if (!Equals(link.Content, caption)) link.Content = caption;
        return full ? 170 : space >= 78 ? 78 : 0;
    }

    private Button CostDisclosure(TextBlock label, bool expanded)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(label);
        content.Children.Add(new FontIcon
        {
            Glyph = expanded ? "\uE70E" : "\uE70D", FontSize = 13, Foreground = SecondaryText,
            VerticalAlignment = VerticalAlignment.Center
        });
        var action = expanded ? "Collapse model costs" : "Show all model costs";
        var button = Button(content, action);
        button.Padding = new(5, 3, 5, 3);
        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(button, expanded ? "CollapseModelCosts" : "ModelCostComparisonTab");
        AutomationProperties.SetHelpText(button, CostSource);
        ToolTipService.SetToolTip(button, action + "\n" + CostSource);
        button.Click += (_, _) => SetCostsExpanded(!expanded);
        return button;
    }

    private void SelectCost(int index)
    {
        costIndex = index;
        UpdateSelectedCost();
        if (costsExpanded) SetCostsExpanded(false);
    }

    private void UpdateSelectedCost()
    {
        var cost = OrderedCosts[costIndex];
        costRoller.Set(cost.Name, CanAnimateWidget);
        AutomationProperties.SetName(costRoller, cost.Description);
        DescribeMetric(costRoller, cost.Description + "\n" + CostSource);
        selectedPrices.Children.Clear();
        summaryDigits.Clear();
        AddReading(cost.Kind switch { "Input" => "In", "Uncached" => "Uncached", _ => null }, cost.First);
        if (cost.Second is { } second)
            AddReading(cost.OtherKind == "Output" ? "Out" : "Cached in", second);

        void AddReading(string? label, string price)
        {
            var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            if (label is not null) group.Children.Add(CostLabel(label, 16));
            group.Children.Add(summaryTubes!.Price(price, PrimaryText, summaryDigits));
            selectedPrices.Children.Add(group);
        }
    }

    private void FlickerCostDigits()
    {
        long now = Environment.TickCount64;
        if (now < nextFlicker) return;
        // One schedule for both layouts. Four events always span more than a minute.
        nextFlicker = now + Random.Shared.Next(21_000, 48_000);
        if (!CanAnimateWidget || exitPending || activeDialog is not null || reordering) return;

        var digits = costsExpanded ? tableDigits : summaryDigits;
        var visible = digits.Where(IsVisibleDigit).ToArray();
        if (visible.Length == 0) return;
        Random.Shared.Shuffle(visible);
        Dip(visible[0], 0);
        if (visible.Length > 1 && Random.Shared.Next(4) == 0)
            Dip(visible[1], Random.Shared.Next(25, 65));

        bool IsVisibleDigit(Image digit)
        {
            if (!digit.IsLoaded || digit.ActualHeight <= 0) return false;
            if (!costsExpanded) return true;
            var center = digit.TransformToVisual(costScroll).TransformPoint(new(digit.ActualWidth / 2, digit.ActualHeight / 2));
            return center.Y >= 0 && center.Y < costScroll.ActualHeight && center.X >= 0 && center.X < costScroll.ActualWidth;
        }

        static void Dip(Image tube, int delay)
        {
            var animation = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.FromMilliseconds(delay), FillBehavior = FillBehavior.Stop
            };
            void Frame(int ms, double opacity) => animation.KeyFrames.Add(new LinearDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)), Value = opacity
            });
            Frame(0, 1);
            Frame(40, .82 + Random.Shared.NextDouble() * .06);
            Frame(86, .99);
            Frame(118, .93);
            Frame(195, 1);
            Storyboard.SetTarget(animation, tube);
            Storyboard.SetTargetProperty(animation, "Opacity");
            var blink = new Storyboard { Children = { animation } };
            blink.Begin();
        }
    }

    private void ShowModelCosts() => SetCostsExpanded(true);

    private void SetCostsExpanded(bool expanded)
    {
        if (closed || exitPending || activeDialog is not null || !root.IsLoaded) return;
        if (expanded != costsExpanded)
        {
            costsExpanded = expanded;
            modelCostArea.Children.Remove(expanded ? costSummary : costTable);
            modelCostArea.Children.Add(expanded ? costTable : costSummary);
            FitWindow();
        }
        (expanded ? collapseCosts : allModels).Focus(FocusState.Programmatic);
    }

    private double FitModelCosts(double availableWidth, double availableHeight, double dpi)
    {
        double width = Math.Max(1, availableWidth - modelCostArea.Margin.Left - modelCostArea.Margin.Right);
        bool wrap = width < 780;
        bool narrow = width < 490;
        double ratesWidth = FitRatesLink(costSummaryRates, width - (wrap ? 490 : 790));
        costSummary.ColumnSpacing = wrap ? 6 : Math.Clamp((width - 740 - ratesWidth) / 4, 10, 48);
        costSummary.RowSpacing = wrap ? 5 : 0;
        costTitle.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        costRoller.FitWidth(narrow ? Math.Clamp(width - 72, 140, 256) : Math.Clamp(width * .26, 188, 300), 20);
        Grid.SetColumn(costSelector, narrow ? 0 : 1);
        Grid.SetColumnSpan(costSelector, narrow ? 4 : 1);
        costSelector.HorizontalAlignment = HorizontalAlignment.Center;
        allModelsLabel.Visibility = width < 410 ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetRow(allModels, narrow ? 1 : 0);
        Grid.SetRow(priceView, wrap ? 1 : 0);
        Grid.SetColumn(priceView, wrap ? 0 : 2);
        Grid.SetColumnSpan(priceView, narrow ? 3 : wrap ? 4 : 1);
        selectedPrices.Spacing = Math.Clamp(width * .05, 14, 54);
        if (summaryTubes is null || dpi != summaryScale)
        {
            summaryScale = dpi;
            summaryTubes = new NixieReadouts(dpi, 36);
            UpdateSelectedCost();
        }

        costSummary.Measure(new(width, double.PositiveInfinity));
        double summaryHeight = costSummary.DesiredSize.Height;
        double chrome = modelCostArea.Margin.Top + CostSeparatorHeight;
        double height = summaryHeight;
        if (costsExpanded)
        {
            FitCostTable(width, dpi, Math.Max(summaryHeight, availableHeight - chrome));
            costTable.Measure(new(width, double.PositiveInfinity));
            height = costTable.DesiredSize.Height;
        }
        costExpansionPixels = (int)Math.Ceiling((height + chrome) * dpi) - (int)Math.Ceiling((summaryHeight + chrome) * dpi);
        return chrome + height;
    }
}
