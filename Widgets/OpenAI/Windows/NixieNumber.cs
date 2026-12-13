using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenAIUsage.Windows;

// The bank never changes width. Cache individual glass cells rather than a separate
// bitmap for every historic value visited by the pen.
internal sealed partial class NixieNumber : Grid
{
    private readonly Border[] cells;
    private readonly Border glass = new();
    private readonly TextBlock glow;
    private readonly TextBlock suffix;
    private readonly Brush amber = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 184, 98));
    private NixieReadouts? atlas;
    private string last = "";

    public NixieNumber(int count, double height)
    {
        var bank = new StackPanel { Orientation = Orientation.Horizontal };
        cells = new Border[count];
        for (int i = 0; i < count; i++)
        {
            cells[i] = new Border { IsHitTestVisible = false };
            bank.Children.Add(cells[i]);
        }
        glow = new TextBlock
        {
            Foreground = new SolidColorBrush(ColorHelper.FromArgb(200, 250, 93, 0)),
            FontFamily = new("Consolas"), FontSize = height * .66, FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center
        };
        suffix = new TextBlock
        {
            Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 222, 150)),
            FontFamily = glow.FontFamily, FontSize = height * .61,
            VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center
        };
        bank.Children.Add(new Grid { Children = { glass, glow, suffix } });
        Children.Add(new Viewbox { Child = bank, Height = height, StretchDirection = StretchDirection.DownOnly });
    }

    public void Set(NixieReadouts sprites, string name, long? number)
    {
        string[] parts = number.HasValue ? Analytics.Compact(number.Value).Split(' ', 2) : [""];
        string digits = parts[0].PadLeft(cells.Length);
        if (sprites != atlas) glass.Child = sprites.Display(" ", amber);
        for (int i = 0; i < cells.Length; i++)
            if (sprites != atlas || digits[i] != last[i])
                cells[i].Child = sprites.Display(digits[i].ToString(), amber);
        last = digits;
        atlas = sprites;
        suffix.Text = glow.Text = number is null ? "—" : parts.Length == 2 ? parts[1] : "";
        string description = number is null ? "No recorded events" : number.Value.ToString("N0") + " tokens";
        AutomationProperties.SetName(this, $"{name}, {description}");
        ToolTipService.SetToolTip(this, $"{name} · {description}");
    }
}
