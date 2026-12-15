using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Serilog;
using Tools.Widgets;
using VirtualKey = Windows.System.VirtualKey;

namespace WaterRipple;

public static class HostedStudio
{
    public static HostedEffect Create(Action<string, string, bool> notify)
    {
        StudioModel? model = null;
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        void ReportPersistence(string error) => dispatcher.TryEnqueue(() =>
        {
            if (model is not null) model.State.PersistenceError = error;
        });

        var store = new SettingsStore(onError: ex =>
        {
            Log.Error(ex, "Settings persistence failed");
            ReportPersistence("Settings could not be saved: " + ex.Message);
        }, onSaved: () => ReportPersistence(""));
        try
        {
            model = new StudioModel(store.Load());
            store.Attach(model.Settings);
            var window = new MainWindow(model, store.FlushAsync, () => store.DiscardAsync().AsTask(), notify);
            window.Closed += (_, _) => store.Dispose();
            return new HostedEffect(window, () => model.State.EffectEnabled, window.Controller.SetHostedEffect,
                window.Controller.ActivateExistingInstance, window.Controller.QuitAsync,
                window.Controller.SetSuspended).TrackWindow();
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }
}

internal sealed class MainWindow : Window
{
    private const int ExtendedStyle = -20;
    private const long Layered = 0x00080000;
    private const uint UseAlpha = 2;
    private readonly IntPtr handle;
    private readonly bool wasLayered;
    private bool hiddenStartup = true;

    internal StudioController Controller { get; }
    internal MainWindow(StudioModel model, Func<System.Threading.Tasks.Task<bool>> flushSettings,
        Func<System.Threading.Tasks.Task> discardSettings, Action<string, string, bool> notify)
    {
        // Keep the native frame transparent during cold activation and monitor placement.
        // Starting the effect can create its controller without opening its panel.
        handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        long style = Native.GetWindowLongPtr(handle, ExtendedStyle).ToInt64();
        wasLayered = (style & Layered) != 0;
        SetExtendedStyle(style | Layered);
        SetAlpha(0);
        Title = "VibeWare – Water Ripple";
        var root = new Grid { DataContext = model };
        EffectStudioLayout.Initialize(this, root, "Water Ripple", "WaterRipple");
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "WaterRipple.ico"));
        Controller = new StudioController(model, this, root, flushSettings, discardSettings, notify);
        var effectSwitch = new ToggleSwitch();
        var effectStatus = Ui.Text("Checking the display GPU…", 13);
        var emergency = new EffectStudioLayout.EmergencyShortcutRow("Ctrl + Alt + Shift + W", "Emergency exit shortcut");
        Ui.Bind(emergency.Toggle, ToggleSwitch.IsOnProperty, model.Settings,
            nameof(AppSettings.EmergencyShortcutEnabled), BindingMode.TwoWay);
        var statusBar = EffectStudioLayout.StatusBar(effectStatus, effectSwitch, isActive: () => model.State.IsCaptureValid);
        var gpuNotice = new InfoBar
        {
            Title = "Screen effect unavailable",
            Severity = InfoBarSeverity.Error,
            IsClosable = false,
            IsOpen = false,
            Margin = new Thickness(12, 0, 12, 8),
            ActionButton = new Button { Content = "Recheck GPU", Command = Controller.RestartCommand }
        };
        var statusHeader = new StackPanel();
        statusHeader.Children.Add(statusBar);
        statusHeader.Children.Add(gpuNotice);
        Grid.SetRow(statusHeader, 0);
        root.Children.Add(statusHeader);

        bool syncingEffect = false, changingEffect = false;
        void RefreshEffectSwitch()
        {
            syncingEffect = true;
            effectSwitch.IsOn = model.State.EffectEnabled;
            effectSwitch.IsEnabled = !changingEffect && (model.State.EffectEnabled || model.State.CanApply);
            syncingEffect = false;
        }
        void RefreshEmergencyStatus()
        {
            string status = model.State.EmergencyShortcutStatus;
            emergency.SetStatus(status, status == EmergencyShortcut.RegisteredStatus);
        }
        void RefreshGpuNotice()
        {
            gpuNotice.Message = model.State.CapabilityText;
            gpuNotice.IsOpen = !model.State.CanApply && model.State.CapabilityText != "Checking the display GPU…";
        }
        void EffectStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(AppState.EffectEnabled) or nameof(AppState.CanApply))
                RefreshEffectSwitch();
            if (e.PropertyName == nameof(AppState.StatusMessage)) effectStatus.Text = model.State.StatusMessage;
            if (e.PropertyName == nameof(AppState.EmergencyShortcutStatus)) RefreshEmergencyStatus();
            if (e.PropertyName is nameof(AppState.CanApply) or nameof(AppState.CapabilityText)) RefreshGpuNotice();
        }
        effectSwitch.Toggled += async (_, _) =>
        {
            if (syncingEffect || changingEffect || effectSwitch.IsOn == model.State.EffectEnabled) return;
            changingEffect = true;
            effectSwitch.IsEnabled = false;
            try { await Controller.ToggleScreenAsync(); }
            finally
            {
                changingEffect = false;
                RefreshEffectSwitch();
            }
        };
        model.State.PropertyChanged += EffectStateChanged;
        RefreshEffectSwitch();
        RefreshEmergencyStatus();
        var controls = new RippleView(model, Controller, this, root, effectSwitch);
        Grid.SetRow(controls, 1);
        root.Children.Add(controls);
        var footer = EffectStudioLayout.FooterBar(emergency,
            WidgetFooter.Create("Water Ripple", () => AboutWindow.Show(this)));
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        root.Loaded += (_, _) => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Controller.SurfaceLoaded);
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) => { e.Handled = Controller.HandleKey(e.Key); }), true);
        Closed += (_, _) =>
        {
            model.State.PropertyChanged -= EffectStateChanged;
            Controller.Dispose();
        };
        AppWindow.Hide();
    }

    internal void Reveal()
    {
        if (hiddenStartup)
        {
            AppWindow.Hide();
            SetAlpha(255);
            if (!wasLayered) SetExtendedStyle(Native.GetWindowLongPtr(handle, ExtendedStyle).ToInt64() & ~Layered);
            hiddenStartup = false;
        }
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore(false);
        Activate();
    }

    private void SetExtendedStyle(long style)
    {
        Marshal.SetLastPInvokeError(0);
        if (Native.SetWindowLongPtr(handle, ExtendedStyle, new IntPtr(style)) == IntPtr.Zero &&
            Marshal.GetLastPInvokeError() is int error && error != 0)
            throw new Win32Exception(error);
    }

    private void SetAlpha(byte alpha)
    {
        if (!Native.SetLayeredWindowAttributes(handle, 0, alpha, UseAlpha)) throw new Win32Exception();
    }
}
