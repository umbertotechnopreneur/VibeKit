using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Tools.Widgets;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private async Task<ContentDialogResult> ShowDialogAsync(string title,UIElement content,
        string? closeButtonText="Close",string? primaryButtonText=null,string? secondaryButtonText=null,
        bool isPrimaryEnabled=true,Func<bool>? onPrimary=null,double width=500,double height=590,bool about=false,
        Func<StackPanel, FrameworkElement>? createFooter=null, bool showScrollbarOnHover=false)
    {
        if(!dialogGate.Wait(0))return ContentDialogResult.None;
        var host=new Window {Title=title};
        if(!about && WidgetAcrylicBackdrop.IsSupported)host.SystemBackdrop=new WidgetAcrylicBackdrop(root.RequestedTheme);
        var surface=new Grid {RequestedTheme=about?ElementTheme.Light:root.RequestedTheme,Background=about?AboutBrush(0xFBFBFC):root.Background};
        surface.RowDefinitions.Add(new(){Height=new(about?0:44)});surface.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});surface.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var titleBar=new StackPanel {Orientation=Orientation.Horizontal,Spacing=10,Margin=new(20,0,60,0),VerticalAlignment=VerticalAlignment.Center};
        if(!about){titleBar.Children.Add(Logo(22));titleBar.Children.Add(Text(title,16,true));surface.Children.Add(titleBar);}
        var body = new ScrollViewer
        {
            Content = content, Margin = about ? new(0) : new(24, 12, 24, 16),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = showScrollbarOnHover ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto
        };
        if (about && content is FrameworkElement aboutContent)
            body.SizeChanged += (_, e) => aboutContent.MinHeight = e.NewSize.Height;

        if (showScrollbarOnHover)
        {
            body.Background = new SolidColorBrush(Colors.Transparent);
            body.PointerEntered += (_, _) => body.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            body.PointerExited += (_, _) => body.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        }
        Grid.SetRow(body,1);surface.Children.Add(body);
        var buttons=new StackPanel {Orientation=Orientation.Horizontal,Spacing=10,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(24,0,24,20)};
        var loaded=new TaskCompletionSource();var result=new TaskCompletionSource<ContentDialogResult>();
        surface.Loaded+=(_,_)=>loaded.TrySetResult();
        bool dismissing=false;
        void Complete(ContentDialogResult choice)=>result.TrySetResult(choice);
        if(about)surface.PreviewKeyDown+=(_,e)=>{if(e.Key==global::Windows.System.VirtualKey.Escape){e.Handled=true;Complete(ContentDialogResult.None);}};
        Button Command(string label,ContentDialogResult choice,bool enabled=true)
        {
            var button=new Button {Content=label,MinWidth=about?118:100,IsEnabled=enabled};
            if (about) button.MinHeight = 42;
            AutomationProperties.SetName(button,label);
            button.Click+=(_,_)=>{if(choice!=ContentDialogResult.Primary || onPrimary is null || onPrimary())Complete(choice);};
            return button;
        }
        if(primaryButtonText is not null)buttons.Children.Add(Command(primaryButtonText,ContentDialogResult.Primary,isPrimaryEnabled));
        if(secondaryButtonText is not null)buttons.Children.Add(Command(secondaryButtonText,ContentDialogResult.Secondary));
        if(closeButtonText is not null)buttons.Children.Add(Command(closeButtonText,ContentDialogResult.None));
        var bottom=createFooter?.Invoke(buttons)??(buttons.Children.Count>0?buttons:null);
        if(bottom is not null){Grid.SetRow(bottom,2);surface.Children.Add(bottom);}
        host.Content=surface;activeDialog=host;
        host.AppWindow.Closing+=(_,e)=>{if(!dismissing){e.Cancel=true;Complete(ContentDialogResult.None);loaded.TrySetResult();}};
        nint owner=WinRT.Interop.WindowNative.GetWindowHandle(this);
        nint hostHandle=WinRT.Interop.WindowNative.GetWindowHandle(host);
        var preferences = settingsWindow;
        nint preferencesHandle = preferences is null ? 0 : WinRT.Interop.WindowNative.GetWindowHandle(preferences);
        try
        {
            host.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"Branding","app-icon.ico"));
            if(!about)
            {
                host.ExtendsContentIntoTitleBar=true;host.SetTitleBar(titleBar);
                host.AppWindow.TitleBar.ButtonBackgroundColor=Colors.Transparent;
                host.AppWindow.TitleBar.ButtonInactiveBackgroundColor=Colors.Transparent;
                host.AppWindow.TitleBar.ButtonForegroundColor=PrimaryText.Color;
                host.AppWindow.TitleBar.ButtonInactiveForegroundColor=SecondaryText.Color;
            }
            // Keep the dialog above the widget, including when the widget is pinned or docked.
            host.AppWindow.IsShownInSwitchers=false;
            SetWindowLongPtr(hostHandle, -8, owner);
            double dpi = root.XamlRoot.RasterizationScale;
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            int w=(int)Math.Min(width*dpi,area.Width*.94),h=(int)Math.Min(height*dpi,area.Height*.94);
            host.AppWindow.MoveAndResize(new(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h));
            if(host.AppWindow.Presenter is OverlappedPresenter p){p.IsMinimizable=false;p.IsMaximizable=false;p.IsResizable=about;}
            SyncOwnedWindowZOrder(host);
            host.Activate();
            SetForegroundWindow(hostHandle);
            await loaded.Task;
            if(result.Task.IsCompleted)return await result.Task;
            EnableWindow(owner,false);
            if (preferencesHandle != 0 && settingsWindow == preferences) EnableWindow(preferencesHandle, false);
            if(Microsoft.UI.Xaml.Input.FocusManager.FindFirstFocusableElement(content) is Control first)first.Focus(FocusState.Programmatic);
            if(!about)Diagnostics.Record("window.preferences","Flat acrylic utility window opened; switchers=False; owned=True.");
            return await result.Task;
        }
        finally
        {
            if (preferencesHandle != 0 && settingsWindow == preferences) EnableWindow(preferencesHandle, true);
            EnableWindow(owner,true);activeDialog=null;dismissing=true;host.Close();dialogGate.Release();
            if (!closed && !exitPending)
            {
                var target = settingsWindow ?? this;
                target.Activate();
                SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(target));
            }
        }
    }
    private async Task ShowAboutAsync()
    {
        ShowWindow();
        var divider = AboutBrush(0xD5DDE6);
        await ShowDialogAsync("About OpenAI Usage", CreateAboutBody(divider), width: 980, height: 530,
            about: true, createFooter: buttons => CreateAboutFooter(buttons, divider));
    }

    private static Grid CreateAboutBody(Brush divider)
    {
        var body = new Grid();
        var identityColumn = new ColumnDefinition { Width = new(51, GridUnitType.Star) };
        var supportColumn = new ColumnDefinition { Width = new(49, GridUnitType.Star) };
        body.ColumnDefinitions.Add(identityColumn);
        body.ColumnDefinitions.Add(supportColumn);
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var identity = new StackPanel { Margin = new Thickness(50, 25, 38, 36) };
        var identityHeader = new Grid { ColumnSpacing = 22 };
        identityHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        identityHeader.ColumnDefinitions.Add(new ColumnDefinition());
        identityHeader.Children.Add(Logo(88));

        var title = AboutText("OpenAI Usage", 32, bold: true);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        var nameAndVersion = new StackPanel { Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
        nameAndVersion.Children.Add(title);
        nameAndVersion.Children.Add(AboutText($"Version {version}", 19, foreground: AboutBrush(0x3D5266)));
        Grid.SetColumn(nameAndVersion, 1);
        identityHeader.Children.Add(nameAndVersion);
        identity.Children.Add(identityHeader);

        var description = AboutText("I built OpenAI Usage to see my Codex allowance, tokens and credits at a glance.", 19);
        description.Margin = new Thickness(0, 28, 0, 0);
        identity.Children.Add(description);

        var notice = AboutText("I provide this software independently and as-is, without warranty.", 18,
            foreground: AboutBrush(0x3D5266));
        notice.Margin = new Thickness(0, 36, 0, 0);
        identity.Children.Add(notice);

        var attribution = AboutText("I'm Umberto Giacobbi · Proprietary", 19);
        attribution.Margin = new Thickness(0, 36, 0, 0);
        identity.Children.Add(attribution);
        body.Children.Add(identity);

        var support = new Grid { Background = AboutBrush(0xEBF5FC) };
        support.RowDefinitions.Add(new RowDefinition());
        support.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var diagnostics = DiagnosticAboutActions.CreateForExplorer(Program.AppId);
        diagnostics.Margin = new Thickness(38, 28, 38, 32);
        support.Children.Add(diagnostics);

        var details = CreateAboutTechnicalDetails();
        Grid.SetRow(details, 1);
        support.Children.Add(details);

        var supportPane = new Border { Child = support, BorderBrush = divider, BorderThickness = new Thickness(1, 0, 0, 0) };
        Grid.SetColumn(supportPane, 1);
        body.Children.Add(supportPane);

        bool stacked = false;
        body.SizeChanged += (_, e) =>
        {
            bool useStackedLayout = e.NewSize.Width < 720;
            if (stacked == useStackedLayout)
                return;

            stacked = useStackedLayout;
            identityColumn.Width = new GridLength(stacked ? 1 : 51, GridUnitType.Star);
            supportColumn.Width = stacked ? new GridLength(0) : new GridLength(49, GridUnitType.Star);
            Grid.SetRow(supportPane, stacked ? 1 : 0);
            Grid.SetColumn(supportPane, stacked ? 0 : 1);
            supportPane.BorderThickness = stacked ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
            identity.Margin = stacked ? new Thickness(28, 25, 28, 36) : new Thickness(50, 25, 38, 36);
            diagnostics.Margin = stacked ? new Thickness(28, 28, 28, 32) : new Thickness(38, 28, 38, 32);
        };
        return body;
    }

    private static Border CreateAboutTechnicalDetails()
    {
        var label = AboutText("Technical details", 15, foreground: AboutBrush(0x3D5266));
        AutomationProperties.SetHeadingLevel(label, AutomationHeadingLevel.Level2);

        var values = new Grid { ColumnSpacing = 16 };
        values.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        values.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        values.ColumnDefinitions.Add(new ColumnDefinition());
        values.Children.Add(AboutText("Separate watchdog", 16));
        var separator = new Border
        {
            Width = 1, Height = 18, Background = AboutBrush(0x8296AA), VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(separator, 1);
        values.Children.Add(separator);
        var limit = AboutText("1 GB process-tree limit", 16);
        Grid.SetColumn(limit, 2);
        values.Children.Add(limit);

        var details = new StackPanel { Spacing = 5 };
        details.Children.Add(label);
        details.Children.Add(values);
        return new Border
        {
            Background = AboutBrush(0xD7E8F7), Padding = new Thickness(26, 10, 26, 18), Child = details
        };
    }

    private static Border CreateAboutFooter(StackPanel buttons, Brush divider)
    {
        var brand = new Image
        {
            Width = 52, Height = 52, Stretch = Stretch.Uniform,
            Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Branding", "VibeWare.png")))
        };
        var manifesto = WidgetAbout.CreateManifestoLink(brand);
        manifesto.Margin = new Thickness(0);
        var publisher = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Center
        };
        publisher.Children.Add(manifesto);
        publisher.Children.Add(new Border { Width = 1, Height = 22, Background = divider, VerticalAlignment = VerticalAlignment.Center });

        var links = WidgetAbout.CreateLinks(ProjectUrl, followTheme: true,
            fontFamily: new FontFamily("Segoe UI"), websiteLabel: "umbertogiacobbi.biz");
        links.VerticalAlignment = VerticalAlignment.Center;
        buttons.Margin = new Thickness(0);
        buttons.VerticalAlignment = VerticalAlignment.Center;

        var footer = new Grid { Padding = new Thickness(30, 10, 18, 10), ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.Children.Add(publisher);
        Grid.SetColumn(links, 1);
        footer.Children.Add(links);
        Grid.SetColumn(buttons, 2);
        footer.Children.Add(buttons);
        bool compact = false;
        footer.SizeChanged += (_, e) =>
        {
            bool useCompactLayout = e.NewSize.Width < 670;
            if (compact == useCompactLayout)
                return;

            compact = useCompactLayout;
            Grid.SetColumnSpan(links, compact ? 2 : 1);
            Grid.SetRow(buttons, compact ? 1 : 0);
        };

        return new Border { BorderBrush = divider, BorderThickness = new Thickness(0, 1, 0, 0), Child = footer };
    }

    private static TextBlock AboutText(string text, double size, bool bold = false, Brush? foreground = null)
    {
        var label = new TextBlock { Text = text, FontSize = size, LineHeight = size * 1.35, TextWrapping = TextWrapping.Wrap };
        if (bold)
            label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        if (foreground is not null)
            label.Foreground = foreground;
        return label;
    }

    private static SolidColorBrush AboutBrush(uint rgb) =>
        new(global::Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
}
