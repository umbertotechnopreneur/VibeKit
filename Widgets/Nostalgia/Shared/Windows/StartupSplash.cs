// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI.ViewManagement;

namespace Tools.Widgets;

public static class StartupSplash
{
    public static void Attach(Window window, string product, string relativeIcon)
    {
        if (window.Content is not Grid root) return;

        var layer = new Grid { Padding = new Thickness(18, 12, 18, 12),
            Style = (Style)Application.Current.Resources["WindowSurfaceStyle"] };
        var content = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(WidgetAboutWindow.ProductIcon(Path.Combine(AppContext.BaseDirectory, relativeIcon), 68));
        content.Children.Add(new TextBlock { Text = product, FontSize = 24,
            FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center };
        brand.Children.Add(new Image { Width = 24, Height = 24,
            Source = new BitmapImage(new Uri("ms-appx:///Nostalgia.WinUI/Assets/VibeWare.png")) });
        brand.Children.Add(new TextBlock { Text = "VibeWare · UmbertoGiacobbi.biz", FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SecondaryTextStyle"] });
        content.Children.Add(brand);
        layer.Children.Add(content);

        Grid.SetRowSpan(layer, Math.Max(1, root.RowDefinitions.Count));
        Grid.SetColumnSpan(layer, Math.Max(1, root.ColumnDefinitions.Count));
        layer.Loaded += RevealStudio;
        root.Children.Add(layer);

        async void RevealStudio(object sender, RoutedEventArgs args)
        {
            layer.Loaded -= RevealStudio;
            await Task.Delay(520);
            if (!layer.IsLoaded) return;
            if (!new UISettings().AnimationsEnabled)
            {
                root.Children.Remove(layer);
                return;
            }

            var fade = new DoubleAnimation { From = 1, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(150)) };
            var transition = new Storyboard();
            Storyboard.SetTarget(fade, layer);
            Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));
            transition.Children.Add(fade);
            transition.Completed += (_, _) => root.Children.Remove(layer);
            transition.Begin();
        }
    }
}
