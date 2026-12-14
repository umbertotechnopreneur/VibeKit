using System.Runtime.InteropServices;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Color = Windows.UI.Color;

namespace OpenAIUsage.Windows;

internal sealed partial class TokenSpikeToast : Window
{
    private const int Width = 440;
    private const int MinimumHeight = 200;
    private static readonly Brush Surface = Ink(0x1D1E20);
    private static readonly Brush BorderInk = Ink(0x494D50);
    private static readonly Brush TextInk = Ink(0xEDF0F4);
    private static readonly Brush SecondaryInk = Ink(0xB8C1CC);
    private static readonly Brush Amber = Ink(0xFFAF29);
    private readonly Grid card;
    private readonly DispatcherTimer dismissal = new() { Interval = TimeSpan.FromSeconds(20) };

    internal TokenSpikeToast(TokenSpike spike, Action openInterval, Action mute)
    {
        Title = "OpenAI Usage · Token spike detected";
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }
        const int cornerPreference = 33;
        int round = 2;
        // Older Windows versions may ignore the request and use square corners.
        _ = DwmSetWindowAttribute(WinRT.Interop.WindowNative.GetWindowHandle(this), cornerPreference, ref round, sizeof(int));

        card = new Grid
        {
            Width = Width, MinHeight = MinimumHeight,
            RequestedTheme = ElementTheme.Dark, Padding = new(21, 8, 15, 17), RowSpacing = 11,
            Background = Surface, BorderBrush = BorderInk, BorderThickness = new(1), CornerRadius = new(10)
        };
        card.RowDefinitions.Add(new() { Height = GridLength.Auto });
        card.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        card.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new Grid();
        header.Children.Add(Label("OpenAI Usage", 15, SecondaryInk));
        var close = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 14, Foreground = SecondaryInk },
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Right, Width = 30, Height = 29,
            MinWidth = 0, MinHeight = 0, Padding = new(0)
        };
        AutomationProperties.SetName(close, "Dismiss token spike");
        ToolTipService.SetToolTip(close, "Dismiss");
        close.Click += (_, _) => Close();
        header.Children.Add(close);
        card.Children.Add(header);

        var body = new Grid { ColumnSpacing = 18, VerticalAlignment = VerticalAlignment.Center };
        body.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new());
        var icon = new Border
        {
            Width = 54, Height = 54, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new(12),
            Background = TokenPaper.Shading(false, (0, 0x37342C), (1, 0x211B13)),
            BorderBrush = Ink(0x50412A), BorderThickness = new(1),
            Child = new Viewbox
            {
                Width = 36, Height = 32,
                Child = TokenHistoryWindow.CreatePulse(Amber)
            }
        };
        body.Children.Add(icon);
        var heading = Label("Token spike detected", 19, TextInk);
        heading.FontWeight = FontWeights.SemiBold;
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        var reading = Label("", 18, SecondaryInk);
        reading.Inlines.Add(new Run
        {
            Text = Analytics.Compact(spike.Tokens).Replace(" ", ""), Foreground = Amber,
            FontSize = 23, FontWeight = FontWeights.SemiBold
        });
        reading.Inlines.Add(new Run { Text = $" tokens in {spike.Minutes} min" });
        var context = Label($"{spike.Ratio:0.#}× your typical rate · This PC", 14, SecondaryInk);
        var details = new StackPanel { Spacing = 3, Children = { heading, reading, context } };
        Grid.SetColumn(details, 1);
        body.Children.Add(details);
        Grid.SetRow(body, 1);
        card.Children.Add(body);

        var actions = new Grid { ColumnSpacing = 14 };
        actions.ColumnDefinitions.Add(new());
        actions.ColumnDefinitions.Add(new());
        var view = ActionButton("View interval", Surface, openInterval);
        var silence = ActionButton("Mute for 1 h", Ink(0x565F67), mute);
        Grid.SetColumn(silence, 1);
        actions.Children.Add(view);
        actions.Children.Add(silence);
        Grid.SetRow(actions, 2);
        card.Children.Add(actions);

        Content = new Viewbox { Child = card, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        card.PointerEntered += (_, _) => dismissal.Stop();
        card.PointerExited += (_, _) => dismissal.Start();
        card.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != VirtualKey.Escape) return;
            args.Handled = true;
            Close();
        };
        dismissal.Tick += (_, _) => Close();
        Closed += (_, _) => dismissal.Stop();
    }

    internal void ShowInWorkArea(RectInt32 workArea, double dpi)
    {
        card.Measure(new(Width, double.PositiveInfinity));
        int margin = (int)Math.Round(16 * dpi);
        int width = Math.Clamp((int)Math.Ceiling(Width * dpi), 1, Math.Max(1, workArea.Width - 2 * margin));
        int height = Math.Clamp((int)Math.Ceiling(card.DesiredSize.Height * dpi), 1, Math.Max(1, workArea.Height - 2 * margin));
        int x = Math.Max(workArea.X, workArea.X + workArea.Width - width - margin);
        int y = Math.Max(workArea.Y, workArea.Y + workArea.Height - height - margin);
        AppWindow.MoveAndResize(new(x, y, width, height));
        AppWindow.Show(activateWindow: false);
        dismissal.Start();
    }

    private Button ActionButton(string label, Brush background, Action action)
    {
        var button = new Button
        {
            Content = label, Background = background, Foreground = TextInk,
            BorderBrush = Ink(0x6B747D), BorderThickness = new(1),
            HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 37
        };
        button.Click += (_, _) =>
        {
            Close();
            try { action(); }
            catch (Exception error) { Diagnostics.Record("tokens.alert.action.failed", error.GetType().Name); }
        };
        return button;
    }

    private static TextBlock Label(string text, double fontSize, Brush foreground) =>
        new() { Text = text, FontSize = fontSize, Foreground = foreground, VerticalAlignment = VerticalAlignment.Center };

    private static SolidColorBrush Ink(uint rgb) => new(Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
