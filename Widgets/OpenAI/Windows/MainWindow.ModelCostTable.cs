using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private readonly Grid costTable = new() { RowSpacing = 5 };
    private readonly Grid costHeader = new();
    private readonly TextBlock costHeading = CostLabel("Model costs", 20, primary: true);
    private readonly HyperlinkButton costTableRates = OfficialModelRatesLink();
    private readonly TextBlock referenceLabel = CostLabel(CostReference, 15);
    private readonly ScrollViewer costScroll = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private Button collapseCosts = null!;
    private (double Dpi, bool Split, bool Stacked, bool Small)? tableLayout;

    private void BuildCostTableHeader()
    {
        Grid.SetRow(costTable, 1);
        costTable.RowDefinitions.Add(new() { Height = GridLength.Auto });
        costTable.RowDefinitions.Add(new() { Height = GridLength.Auto });
        costHeader.ColumnDefinitions.Add(new());
        costHeader.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        costHeader.Children.Add(CostTitleWithRates(costHeading, costTableRates));
        collapseCosts = CostDisclosure(referenceLabel, true);
        Grid.SetColumn(collapseCosts, 1);
        costHeader.Children.Add(collapseCosts);
        costTable.Children.Add(costHeader);
        AutomationProperties.SetName(costScroll, ModelCostsTitle);
        AutomationProperties.SetHelpText(costScroll,
            $"{CostSource}. Sorted by highest cost. Choose a model to show it on the roller. Escape to collapse.");
        Grid.SetRow(costScroll, 1);
        costTable.Children.Add(costScroll);
    }

    private void FitCostTable(double width, double dpi, double heightLimit)
    {
        // Read down the left column first, exactly as the roller steps through the list.
        const double gutter = 36;
        bool split = width >= 800;
        double columnWidth = split ? (width - gutter) / 2 : width;
        bool stacked = columnWidth < 470;
        bool small = columnWidth < 370;
        costHeading.FontSize = small ? 15 : 20;
        referenceLabel.FontSize = small ? 12 : 15;
        FitRatesLink(costTableRates, width - 310);
        costHeader.Measure(new(width, double.PositiveInfinity));
        costScroll.MaxHeight = Math.Max(32, heightLimit - costHeader.DesiredSize.Height - costTable.RowSpacing);
        var next = (dpi, split, stacked, small);
        if (next == tableLayout) return;

        tableDigits.Clear();
        var tubes = new NixieReadouts(dpi, small ? 23 : stacked ? 26 : 29);
        var columns = new Grid();
        var first = new StackPanel { Spacing = 2 };
        columns.ColumnDefinitions.Add(new());
        columns.Children.Add(first);
        var second = new StackPanel { Spacing = 2 };
        if (split)
        {
            columns.ColumnDefinitions.Add(new() { Width = new(gutter) });
            columns.ColumnDefinitions.Add(new());
            var separator = new Border { Background = SecondaryText, Opacity = .24, Width = 1, Margin = new(0, 3, 0, 3) };
            Grid.SetColumn(separator, 1);
            columns.Children.Add(separator);
            Grid.SetColumn(second, 2);
            columns.Children.Add(second);
        }

        int midpoint = (OrderedCosts.Length + 1) / 2;
        for (int i = 0; i < OrderedCosts.Length; i++)
        {
            var column = split && i >= midpoint ? second : first;
            column.Children.Add(CreateCostRow(i, tubes, stacked, small));
        }
        costScroll.Content = columns;
        tableLayout = next;
    }

    private Button CreateCostRow(int index, NixieReadouts tubes, bool stacked, bool small)
    {
        var cost = OrderedCosts[index];
        var row = new Grid { ColumnSpacing = small ? 4 : 8 };
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var name = CostLabel(cost.Name, small ? 14 : stacked ? 16 : 18, primary: true);
        row.Children.Add(new Viewbox
        {
            Child = name, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
        });

        AddPrice(1, FirstSlots, cost.First, cost.Kind switch { "Input" => "in", "Uncached" => "uncached", _ => "" });
        AddPrice(2, SecondSlots, cost.Second, cost.OtherKind switch { "Output" => "out", "Cached input" => "cached in", _ => "" });

        var button = Button(row, cost.Description);
        button.Padding = new(2, 2, 2, 2);
        button.MinHeight = 0;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetAutomationId(button, $"ModelCost{index}");
        button.Click += (_, _) => SelectCost(index);
        return button;

        void AddPrice(int column, int slots, string? price, string qualifier)
        {
            // Both groups reserve the same positions in every row, including a missing second rate.
            var reading = tubes.Price(price ?? "", PrimaryText, tableDigits, slots);
            if (price is null) reading.Opacity = .55;
            var group = new StackPanel
            {
                Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center, Spacing = stacked ? 0 : 5,
                Width = tubes.Width(slots) + (stacked ? 0 : 68)
            };
            group.Children.Add(reading);
            if (qualifier.Length > 0)
            {
                var caption = CostLabel(qualifier, stacked ? 12 : 14);
                if (stacked) caption.HorizontalAlignment = HorizontalAlignment.Center;
                group.Children.Add(caption);
            }
            Grid.SetColumn(group, column);
            row.Children.Add(group);
        }
    }
}
