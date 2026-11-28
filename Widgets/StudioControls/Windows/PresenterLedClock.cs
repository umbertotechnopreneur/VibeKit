using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace VibeKit.StudioControls.Windows;

/// <summary>Scalable seven-segment type. Only segments that change are repainted each second.</summary>
internal sealed partial class PresenterLedClock : UserControl
{
    // A through G run clockwise from the top, followed by the middle bar.
    private static readonly byte[] DigitMasks = [0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F];
    private static readonly Point[][] Segments =
    [
        [new(5, 1), new(43, 1), new(36, 8), new(12, 8)],
        [new(46, 4), new(46, 36), new(42, 40), new(38, 36), new(38, 12)],
        [new(42, 44), new(46, 48), new(46, 80), new(38, 72), new(38, 48)],
        [new(5, 83), new(12, 76), new(36, 76), new(43, 83)],
        [new(2, 48), new(6, 44), new(10, 48), new(10, 72), new(2, 80)],
        [new(2, 4), new(10, 12), new(10, 36), new(6, 40), new(2, 36)],
        [new(6, 42), new(12, 38), new(36, 38), new(42, 42), new(36, 46), new(12, 46)]
    ];

    private readonly StackPanel glyphs = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private Brush? lit, unlit;
    private string value = "";

    internal PresenterLedClock()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        IsTabStop = false;
        Content = new Viewbox { Child = glyphs, Stretch = Stretch.Uniform };
        AutomationProperties.SetAutomationId(this, "PresenterClock");
    }

    internal void SetPalette(Brush active, Brush inactive)
    {
        lit = active;
        unlit = inactive;
        for (int i = 0; i < value.Length; i++) Paint((Canvas)glyphs.Children[i], value[i]);
    }

    internal void Show(string time)
    {
        if (value == time) return;
        // A plus sign can appear in overtime and long sessions can add minute digits.
        if (value.Length != time.Length || value.IndexOf(':') != time.IndexOf(':') ||
            value.StartsWith('+') != time.StartsWith('+'))
        {
            glyphs.Children.Clear();
            foreach (char character in time) glyphs.Children.Add(CreateGlyph(character));
            value = "";
        }
        for (int i = 0; i < time.Length; i++)
            if (value.Length == 0 || value[i] != time[i]) Paint((Canvas)glyphs.Children[i], time[i]);
        value = time;
        AutomationProperties.SetName(this, value);
    }

    private static Canvas CreateGlyph(char character)
    {
        var glyph = new Canvas { Height = 84, Width = character switch { ':' => 12, '+' => 34, _ => 48 } };
        if (character == ':')
        {
            AddBar(2, 21, 8, 8);
            AddBar(2, 55, 8, 8);
        }
        else if (character == '+')
        {
            AddBar(2, 39, 30, 6);
            AddBar(14, 27, 6, 30);
        }
        else
        {
            foreach (var outline in Segments)
            {
                var polygon = new Polygon { Points = new PointCollection() };
                foreach (var point in outline) polygon.Points.Add(point);
                glyph.Children.Add(polygon);
            }
        }
        return glyph;

        void AddBar(double x, double y, double width, double height)
        {
            var bar = new Rectangle { Width = width, Height = height, RadiusX = 1, RadiusY = 1 };
            Canvas.SetLeft(bar, x);
            Canvas.SetTop(bar, y);
            glyph.Children.Add(bar);
        }
    }

    private void Paint(Canvas glyph, char character)
    {
        int mask = char.IsAsciiDigit(character) ? DigitMasks[character - '0'] : 0x7F;
        for (int i = 0; i < glyph.Children.Count; i++)
        {
            var segment = (Shape)glyph.Children[i];
            var color = (mask & (1 << i)) != 0 ? lit : unlit;
            if (segment.Fill != color) segment.Fill = color;
        }
    }

    // Expose a single readable time to Narrator, independent of its segment geometry.
    protected override AutomationPeer OnCreateAutomationPeer() => new ClockPeer(this);

    private sealed class ClockPeer(PresenterLedClock owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        protected override string GetNameCore() => owner.value;
        protected override IList<AutomationPeer> GetChildrenCore() => [];
    }
}
