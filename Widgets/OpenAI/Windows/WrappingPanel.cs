using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace OpenAIUsage.Windows;

internal sealed class WrappingPanel(double gap = 8) : Panel
{
    private const double MinimumWidthRatio = .84;
    private int[] rowEnds = [];

    private static double PlanningWidth(IWidgetTile tile) =>
        Math.Max(tile.MinimumTileWidth, tile.PreferredWidth * MinimumWidthRatio);

    internal double WidthForTwoRows(IWidgetTile[] tiles, bool preferred)
    {
        var widths = tiles.Select(tile => preferred ? tile.PreferredWidth : PlanningWidth(tile)).ToArray();
        double total = widths.Sum() + Math.Max(0, widths.Length - 1) * gap;
        if (widths.Length <= 2) return total;

        double first = 0, best = total;
        for (int i = 0; i < widths.Length - 1; i++)
        {
            first += widths[i] + (i > 0 ? gap : 0);
            best = Math.Min(best, Math.Max(first, total - first - gap));
        }
        return best;
    }

    // Breaks depend only on the viewport and configured fields. The same breaks
    // are used for measuring, arranging and drawing the insertion marker.
    public int PlanRows(IWidgetTile[] tiles, double available, bool singleRow)
    {
        int n = tiles.Length;
        var plan = new (int Rows, double Widest, double Cost, int End)[n + 1];
        for (int start = n - 1; start >= 0; start--)
        {
            double required = 0;
            for (int end = start; end < n; end++)
            {
                required += PlanningWidth(tiles[end]) + (end > start ? gap : 0);
                if (!singleRow && end > start && required > available + .001) break;
                var tail = plan[end + 1];
                // Prefer the smallest feasible row count, then the narrowest widest row.
                // Extra space can now grow the same groups instead of shuffling their fields.
                var candidate = (1 + tail.Rows, Math.Max(required, tail.Widest),
                    required * required + tail.Cost, end + 1);
                if (plan[start].Rows == 0 || candidate.CompareTo(plan[start]) < 0)
                    plan[start] = candidate;
            }
        }

        var ends = new int[plan[0].Rows];
        for (int i = 0, start = 0; i < ends.Length; i++)
            start = ends[i] = plan[start].End;
        if (!rowEnds.SequenceEqual(ends))
        {
            rowEnds = ends;
            InvalidateMeasure();
        }
        return ends.Length;
    }

    public void FitRows(IWidgetTile[] tiles, double width)
    {
        Width = width;
        var widths = new double[tiles.Length];
        double fontSize = 20;
        int start = 0;
        foreach (int end in rowEnds)
        {
            double space = width - (end - start - 1) * gap;
            double weight = 0, capped = 0;
            for (int i = start; i < end; i++)
            {
                weight += tiles[i].PreferredWidth;
                if (!tiles[i].CanExpand) capped += tiles[i].PreferredWidth;
            }
            // Shrink together on narrow rows. Only expandable fields share surplus width.
            if (space <= weight) capped = 0;
            double flexible = weight - capped;
            double cumulative = 0, previous = 0;
            for (int i = start; i < end; i++)
            {
                if (capped > 0 && !tiles[i].CanExpand)
                    widths[i] = tiles[i].PreferredWidth;
                else
                {
                    cumulative += tiles[i].PreferredWidth;
                    double right = cumulative >= flexible ? space - capped : Math.Round((space - capped) * cumulative / flexible);
                    widths[i] = right - previous;
                    previous = right;
                }
                fontSize = Math.Min(fontSize, tiles[i].FontLimit(widths[i]));
            }
            start = end;
        }
        for (int i = 0; i < tiles.Length; i++) tiles[i].FitWidth(widths[i], fontSize);
    }

    protected override Size MeasureOverride(Size availableSize) => Layout(arrange: false);

    protected override Size ArrangeOverride(Size finalSize)
    {
        Layout(arrange: true);
        return finalSize;
    }

    private Size Layout(bool arrange)
    {
        // The collection can change before the queued fit runs.
        if (rowEnds.Length == 0 || rowEnds[^1] != Children.Count) return new(0, 0);
        int start = 0;
        double y = 0;
        foreach (int end in rowEnds)
        {
            if (start > 0) y += gap;
            double rowHeight = 0, x = 0;
            if (arrange && end == start + 1)
                x = Math.Max(0, (Width - ((FrameworkElement)Children[start]).Width) / 2);
            for (int i = start; i < end; i++)
            {
                var child = (FrameworkElement)Children[i];
                if (!arrange) child.Measure(new Size(child.Width, double.PositiveInfinity));
                double height = child.DesiredSize.Height;
                rowHeight = Math.Max(rowHeight, height);
                if (arrange) child.Arrange(new Rect(x, y, child.Width, height));
                x += child.Width + gap;
            }
            y += rowHeight;
            start = end;
        }
        return new Size(Width, y);
    }
}
