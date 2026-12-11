using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    internal static string IconPath => Path.Combine(AppContext.BaseDirectory, "StudioControls.ico");
    private Window? about;

    internal void ShowFromTray()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
    }

    internal void ShowAbout()
    {
        if (about is null)
        {
            var dialog = new Window { Title = localization.Text("About") + " Studio Controls" };
            dialog.AppWindow.SetIcon(IconPath);
            var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var area = display.WorkArea;
            double scale = root.XamlRoot?.RasterizationScale ?? 1;
            int width = Math.Min((int)Math.Round(520 * scale), area.Width);
            int height = Math.Min((int)Math.Round(420 * scale), area.Height);
            dialog.AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2,
                area.Y + (area.Height - height) / 2, width, height));
            if (dialog.AppWindow.Presenter is OverlappedPresenter frame)
                frame.IsResizable = frame.IsMaximizable = false;

            var icon = new Image
            {
                Source = new BitmapImage(new Uri("ms-appx:///Assets/icons/hicolor/256x256/apps/biz.vibeware.StudioControls.png")),
                Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center
            };
            var title = Centered("Studio Controls", 30, 0xF1E9D8);
            title.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            var movement = Centered(localization.Text("Part of the VibeWare movement"), 14, 0xB8D1DD);
            var motto = Centered("Human intent, AI execution, and plenty of tokens", 15, 0xF1E9D8);
            var link = new HyperlinkButton
            {
                Content = localization.Text("VibeWare manifesto"),
                NavigateUri = new Uri("https://umbertogiacobbi.biz/vibeware/manifesto"),
                Foreground = Brush(0xB8D1DD), HorizontalAlignment = HorizontalAlignment.Center
            };
            var hero = new StackPanel { Padding = new Thickness(24), Spacing = 8, RequestedTheme = ElementTheme.Dark,
                Background = Brush(0x192128) };
            foreach (var item in new UIElement[] { icon, movement, title, motto, link }) hero.Children.Add(item);

            var author = new HyperlinkButton
            {
                Content = "Umberto Giacobbi", NavigateUri = new Uri("https://umbertogiacobbi.biz"),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
            var footer = new StackPanel { Padding = new Thickness(16, 8, 16, 12) };
            footer.Children.Add(author);
            footer.Children.Add(new TextBlock { Text = "v" + version, HorizontalAlignment = HorizontalAlignment.Center });
            var body = new StackPanel { RequestedTheme = root.RequestedTheme };
            body.Children.Add(hero);
            body.Children.Add(footer);
            dialog.Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

            static TextBlock Centered(string text, double size, uint color) => new()
            {
                Text = text, FontSize = size, Foreground = Brush(color), TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.WrapWholeWords
            };
            Closed += CloseAbout;
            dialog.Closed += (_, _) => { Closed -= CloseAbout; about = null; };
            about = dialog;

            void CloseAbout(object sender, WindowEventArgs args) => dialog.Close();
        }
        if (about.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        about.Activate();
    }
}
