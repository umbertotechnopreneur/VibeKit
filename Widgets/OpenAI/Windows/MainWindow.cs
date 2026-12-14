using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Tools.Widgets;
using Windows.ApplicationModel;
using Windows.UI.ViewManagement;
using global::Windows.Graphics;
using WindowsColor = global::Windows.UI.Color;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow : Window
{
    private const string StartupTaskId = "OpenAIUsageStartup";
    private const string ProjectUrl = "https://github.com/umbertotechnopreneur/VibeKit/tree/main/Widgets/OpenAI";
    private const string ManifestoUrl = "https://umbertogiacobbi.biz/vibeware/manifesto";
    private static readonly int[] WindowOpacityOptions = [25, 50, 75, 100];
    private static readonly SolidColorBrush PrimaryText = new(), SecondaryText = new(), WarningText = new();
    private static readonly FontFamily MetricFont = new("Cascadia Mono, Consolas");
    private readonly Storage storage=new();
    private WidgetSettings settings;
    private readonly SettingsSaveQueue settingsWriter;
    private string? settingsError;
    private bool exitPending;
    private WidgetState state=new();
    private readonly Grid root=new() { Background=new SolidColorBrush(Colors.Transparent) };
    private readonly SolidColorBrush widgetTint = new();
    private readonly UISettings systemSettings=new();
    private readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromSeconds(1)}, refresh=new(){Interval=TimeSpan.FromSeconds(60)};
    private readonly CancellationTokenSource lifetime=new();
    private readonly SemaphoreSlim dialogGate=new(1,1);
    private InputNonClientPointerSource? nonClientInput;
    private TrayIcon? tray;
    private Window? activeDialog;
    private bool busy, closed, allowClose, closingPrompt, refreshPending;
    private bool addedLayeredStyle;
    private DateTimeOffset lastResetRefresh=DateTimeOffset.MinValue;

    public MainWindow()
    {
        tokenReader = new LocalTokenReader(storage.DirectoryPath);
        SettingsForEditing editableSettings;
        try { editableSettings = storage.LoadSettingsForEditing(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            editableSettings = new(new(), "Settings could not be read. " + error.Message);
            Diagnostics.Record("settings.failed", error.Message);
        }
        settings = editableSettings.Settings;
        settingsError = editableSettings.RecoveryMessage;
        settingsWriter = new SettingsSaveQueue(storage.SaveSettings);
        settingsWriter.Saved += error => DispatcherQueue.TryEnqueue(() =>
        {
            if (closed) return;
            settingsError = error?.Message;
            UpdateSettingsStatus();
            if (error is not null)
            {
                Diagnostics.Record("settings.failed", error.Message);
                tray?.NotifyError("Could not save settings. Changes are active for this session.");
            }
        });
        if (!WindowOpacityOptions.Contains(settings.WindowOpacityPercent))
            settings.WindowOpacityPercent = 100;
        Title="OpenAI Usage";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"Branding","app-icon.ico"));
        if(AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(true,false);
            presenter.IsMinimizable=false; presenter.IsMaximizable=false; presenter.IsResizable=true;
        }
        ApplySystemTheme();
        if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
            SystemBackdrop = new MicaBackdrop();
        else if (WidgetAcrylicBackdrop.IsSupported)
            SystemBackdrop = new WidgetAcrylicBackdrop(root.RequestedTheme);
        systemSettings.ColorValuesChanged+=ThemeChanged;
        BuildWidgetMenu();
        ApplyTopmost();

        BuildResponsiveLayout();
        ApplySize();
        root.Children.Add(new Border { Background = widgetTint, IsHitTestVisible = false });
        root.Children.Add(WarmAccent(.24, .72, .32, 28, 248, 112, 42));
        root.Children.Add(WarmAccent(.68, .25, .28, 23, 233, 65, 68));
        root.Children.Add(widgetBody);
        BuildModelCosts();
        root.KeyDown += (_, args) =>
        {
            if (args.Key != global::Windows.System.VirtualKey.Escape || widgetMenu.IsOpen) return;
            if (costsExpanded)
            {
                args.Handled = true;
                SetCostsExpanded(false);
                return;
            }
            if (reordering)
            {
                args.Handled = true;
                SetReordering(false);
                return;
            }
            if (IsCompact) return;
            args.Handled = true;
            SetCompactMode(true);
            menuButton.Focus(FocusState.Programmatic);
        };
        Content=root;
        var startupBounds = ResolveSavedPlacement();
        if (startupBounds is { } savedBounds) RestoreWindowBounds(savedBounds);
        root.SizeChanged += (_, _) => QueueLayout();
        strip.SizeChanged += (_, _) => QueueLayout();
        clock.Tick+=(_,_)=>Tick(); refresh.Tick+=async(_,_)=>await RefreshAsync();
        root.Loaded += OnWidgetLoaded;
        AppWindow.Closing+=AskToClose;
        Closed+=(_,_)=>{closed=true;desktopAppBar?.Dispose();CloseSettings();activeDialog?.Close();CloseUsageWindows();tray?.Dispose();clock.Stop();refresh.Stop();lifetime.Cancel();systemSettings.ColorValuesChanged-=ThemeChanged;};

        void OnWidgetLoaded(object sender, RoutedEventArgs args)
        {
            root.Loaded -= OnWidgetLoaded;
            root.XamlRoot.Changed += (_, _) => QueueLayout();
            // Activation may reposition the HWND after a move to a different DPI.
            if (startupBounds is { } bounds) RestoreWindowBounds(bounds);
            // Placements saved before the inline cost row may need a little more height.
            autoSizing = startupBounds is null;
            fitHeight = true;
            if (startupBounds is not null) requestedSize = AppWindow.ClientSize;
            FitWindow();
            try { ApplyOpacity(settings.WindowOpacityPercent); }
            catch (Win32Exception error) { Diagnostics.Record("window.opacity.failed", error.Message); }
            try { tray=new TrayIcon(Path.Combine(AppContext.BaseDirectory,"Branding","app-icon.ico"),ShowWindow,
                ()=>{ShowWindow();_=ShowAboutAsync();},()=>{ShowWindow();_=ShowSettingsAsync();},
                ()=>OpenLink("https://umbertogiacobbi.biz"),()=>OpenLink(ManifestoUrl),ExitApplication,ShowTokenHistory);
                Diagnostics.Record("tray.ready","Native notification icon registered."); }
            catch(Exception error) { Diagnostics.Record("tray.unavailable",error.Message); }
            ApplyTaskbarVisibility();

            if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, StartTracking))
                StartTracking();
        }

        async void StartTracking()
        {
            if (closed || exitPending) return;
            if (startupBounds is null) SaveWindowPlacement();
            else observedPlacement = ReadWindowPlacement();
            RestorePreferredDock();
            trackingPlacement = true;
            AppWindow.Changed += (_, change) =>
            {
                if ((change.DidPositionChange || change.DidSizeChange) && trackingPlacement && !closed && !exitPending)
                    SaveWindowPlacement();
            };
            clock.Start(); refresh.Start(); await RefreshAsync();
        }
    }

    private void Tick()
    {
        FlickerCostDigits();
        UpdateLocalHistory();
        UpdateMenuStatus();
        var now = DateTimeOffset.UtcNow;
        long timestamp = now.ToUnixTimeSeconds();
        UpdateDetails(timestamp);
        UpdateVoucherExpiry(timestamp);
        bool resetDue = state.ResetsAt <= timestamp || state.FiveHourAllowance?.ResetsAt <= timestamp ||
            state.WeeklyAllowance?.ResetsAt <= timestamp;
        if (resetDue && !busy && state.Connected && now - lastResetRefresh > TimeSpan.FromMinutes(1))
        {
            lastResetRefresh = now;
            _ = RefreshAsync();
        }
    }

    private void ApplyOpacity(int percent)
    {
        const int extendedStyleIndex = -20;
        const int layeredStyle = 0x00080000;
        const uint useAlpha = 0x00000002;
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        nint style = GetWindowLongPtr(hwnd, extendedStyleIndex);
        if (style == 0 && Marshal.GetLastPInvokeError() is not 0 and var readError)
            throw new Win32Exception(readError);

        bool alreadyLayered = (style & layeredStyle) != 0;
        if (percent == 100 && !alreadyLayered) return;
        if (!alreadyLayered)
        {
            if (SetWindowLongPtr(hwnd, extendedStyleIndex, style | layeredStyle) == 0 &&
                Marshal.GetLastPInvokeError() is not 0 and var styleError)
                throw new Win32Exception(styleError);
            addedLayeredStyle = true;
        }

        byte alpha = (byte)Math.Round(255 * percent / 100.0);
        if (!SetLayeredWindowAttributes(hwnd, 0, alpha, useAlpha))
        {
            int error = Marshal.GetLastPInvokeError();
            if (!alreadyLayered)
            {
                SetWindowLongPtr(hwnd, extendedStyleIndex, style);
                addedLayeredStyle = false;
            }
            throw new Win32Exception(error);
        }

        if (percent == 100 && addedLayeredStyle)
        {
            if (SetWindowLongPtr(hwnd, extendedStyleIndex, style & ~layeredStyle) == 0 &&
                Marshal.GetLastPInvokeError() is not 0 and var styleError)
                throw new Win32Exception(styleError);
            addedLayeredStyle = false;
        }
    }
    private void ApplyTaskbarVisibility() => AppWindow.IsShownInSwitchers = settings.ShowInTaskbar || tray?.IsAvailable != true;
    private void ShowWindow()
    {
        bool restoring = !AppWindow.IsVisible;
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        AppWindow.Show();
        if (restoring && root.IsLoaded && !exitPending) RestorePreferredDock();
        var target = activeDialog ?? settingsWindow ?? this;
        target.Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(target));
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
    private async void ExitApplication()
    {
        if (exitPending) return;
        exitPending = true;
        root.IsHitTestVisible = false;
        CloseSettings();
        activeDialog?.Close();
        try
        {
            if (trackingPlacement) SaveWindowPlacement();
            await settingsWriter.FlushAsync();
            allowClose = true;
            Close();
        }
        catch (Exception error)
        {
            settingsError = error.Message;
            Diagnostics.Record("settings.failed", error.Message);
            ShowWindow();
            await ShowDialogAsync("Settings were not saved", Text(error.Message + " Retry Exit to save again.", 15), height: 280);
        }
        finally { exitPending = false; root.IsHitTestVisible = true; }
    }
    internal static void OpenLink(string url)
    {
        object? windows = null, desktop = null, view = null, shell = null;
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                throw new ArgumentException("Expected an HTTPS link.", nameof(url));

            // Use the existing Explorer desktop to start external apps outside the widget's job.
            var shellWindowsClass = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
            windows = Activator.CreateInstance(Type.GetTypeFromCLSID(shellWindowsClass, throwOnError: true)!);
            const int desktopWindow = 8, needDispatch = 1, showNormal = 1;
            object location = 0;
            object root = null!;
            desktop = ((dynamic)windows!).FindWindowSW(ref location, ref root, desktopWindow, out int _, needDispatch);
            if (desktop is null) throw new InvalidOperationException("The Explorer desktop is unavailable.");
            view = ((dynamic)desktop).Document;
            shell = ((dynamic)view!).Application;
            ((dynamic)shell!).ShellExecute(uri.AbsoluteUri, "", "", "open", showNormal);
        }
        catch (Exception error) { Diagnostics.Record("link.failed", error.GetType().Name); }
        finally
        {
            foreach (var instance in new[] { shell, view, desktop, windows })
                if (instance is not null && System.Runtime.InteropServices.Marshal.IsComObject(instance))
                    System.Runtime.InteropServices.Marshal.ReleaseComObject(instance);
        }
    }
    private async void AskToClose(AppWindow sender,AppWindowClosingEventArgs args)
    {
        if(allowClose)return;
        args.Cancel=true; if(closingPrompt || dialogGate.CurrentCount==0)return; closingPrompt=true;
        try
        {
            var choice=await ShowDialogAsync("OpenAI Usage · Close",
                Text(tray?.IsAvailable==true?"Keep monitoring in the notification area, or exit the app.":"The notification area is unavailable. You can exit or keep the widget open.",15),
                closeButtonText:"Cancel",primaryButtonText:"Hide to tray",secondaryButtonText:"Exit",isPrimaryEnabled:tray?.IsAvailable==true,width:500,height:280);
            if(choice==ContentDialogResult.Secondary)ExitApplication();
            else if (choice == ContentDialogResult.Primary && tray?.IsAvailable == true)
            {
                CloseSettings();
                SaveWindowPlacement();
                if (costsExpanded) SetCostsExpanded(false);
                AppWindow.Hide();
                LeaveDock();
            }
        }
        catch(Exception error){Diagnostics.Record("close.prompt.failed",error.Message);}
        finally{closingPrompt=false;}
    }
    private static Image Logo(double size)=>new(){Source=new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory,"Branding","app-icon-512.png"))),Width=size,Height=size,HorizontalAlignment=HorizontalAlignment.Left};
    private void ThemeChanged(UISettings sender,object args)=>DispatcherQueue.TryEnqueue(ApplySystemTheme);
    private void ApplySystemTheme()
    {
        var background=systemSettings.GetColorValue(UIColorType.Background);
        bool dark=background.R*299+background.G*587+background.B*114<128000;
        root.RequestedTheme=dark?ElementTheme.Dark:ElementTheme.Light;
        widgetTint.Color = dark ? ColorHelper.FromArgb(110, 9, 17, 26) : Colors.Transparent;
        if (SystemBackdrop is WidgetAcrylicBackdrop acrylic)
            acrylic.SetTheme(root.RequestedTheme);
        root.Background=new SolidColorBrush(WidgetAcrylicBackdrop.IsSupported?Colors.Transparent:dark?ColorHelper.FromArgb(255,24,30,37):ColorHelper.FromArgb(255,245,249,252));
        PrimaryText.Color=dark?ColorHelper.FromArgb(255,235,241,249):ColorHelper.FromArgb(255,23,39,62);
        SecondaryText.Color=dark?ColorHelper.FromArgb(255,194,205,221):ColorHelper.FromArgb(255,69,87,111);
        WarningText.Color=dark?ColorHelper.FromArgb(255,255,203,107):ColorHelper.FromArgb(255,148,82,0);
        ApplyMenuTheme(dark);
        if (settingsWindow is { Content: Panel settingsSurface } preferences)
            ApplySettingsTheme(preferences, settingsSurface);
        if(activeDialog is { ExtendsContentIntoTitleBar: true, Content: Grid dialogRoot })
        {
            dialogRoot.RequestedTheme=root.RequestedTheme;
            if (activeDialog.SystemBackdrop is WidgetAcrylicBackdrop dialogAcrylic)
                dialogAcrylic.SetTheme(dialogRoot.RequestedTheme);
            dialogRoot.Background=root.Background;
            activeDialog.AppWindow.TitleBar.ButtonForegroundColor=PrimaryText.Color;
            activeDialog.AppWindow.TitleBar.ButtonInactiveForegroundColor=SecondaryText.Color;
        }
    }

    private static WindowsColor Rgb(uint rgb) =>
        ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static Border WarmAccent(double x, double y, double radiusX, byte alpha, byte red, byte green, byte blue) =>
        new()
        {
            IsHitTestVisible = false,
            Background = new RadialGradientBrush
            {
                Center = new(x, y),
                RadiusX = radiusX,
                RadiusY = .82,
                GradientStops =
                {
                    new() { Color = ColorHelper.FromArgb(alpha, red, green, blue) },
                    new() { Color = ColorHelper.FromArgb((byte)(alpha / 3), red, green, blue), Offset = .56 },
                    new() { Color = ColorHelper.FromArgb(0, red, green, blue), Offset = 1 }
                }
            }
        };

    private static TextBlock Text(string text,double size,bool bold=false)=>new(){Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap,FontWeight=bold?Microsoft.UI.Text.FontWeights.SemiBold:Microsoft.UI.Text.FontWeights.Normal,Foreground=PrimaryText};
    private static Button Button(string glyph, string tooltip, Brush? foreground = null) =>
        Button(new FontIcon { Glyph = glyph, FontSize = 16, Foreground = foreground ?? PrimaryText }, tooltip);

    private static Button Button(UIElement icon, string tooltip)
    {
        var button = new Button
        {
            Content = icon,
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new(0),
            Padding = new(5),
            MinWidth = 26
        };
        ToolTipService.SetToolTip(button, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tooltip);
        return button;
    }
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll")]private static extern bool EnableWindow(nint window,bool enabled);
}
