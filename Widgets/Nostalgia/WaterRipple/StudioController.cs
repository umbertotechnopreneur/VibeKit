using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using Tools.Widgets;
using VirtualKey = Windows.System.VirtualKey;

namespace WaterRipple;

internal sealed class DelegateCommand(Action execute) : ICommand
{
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute();
    public event EventHandler? CanExecuteChanged { add { } remove { } }
}

internal sealed partial class StudioController : IDisposable
{
    private readonly StudioModel model;
    private readonly MainWindow window;
    private readonly Action<string, string, bool> notify;
    private readonly FrameworkElement surface;
    private readonly IntPtr hwnd;
    private readonly StudioDiagnostics diagnostics;
    private readonly CaptureConsentService captureConsent;
    private readonly EmergencyShortcut emergencyShortcut;
    private readonly ScreenEffectInput input;
    private readonly CloseSequence closeSequence;
    private bool closeFailureOpen;
    private readonly Dictionary<string, (DisplayTarget Display, ScreenEffectSession Session)> screens = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> displayFailures = new(StringComparer.OrdinalIgnoreCase);
    private DisplayTarget[] connectedDisplays = [];
    private bool announcedEffect, applyingDisplaySelection, suspendedForAppearance;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer performanceTimer, gpuJokeTimer;

    private readonly Stopwatch performanceClock = Stopwatch.StartNew();
    private double lastTick;
    private int lateTicks;
    private readonly DesktopEffectRecovery recovery;
    private long generation;
    internal ICommand RestartCommand { get; }
    internal ICommand OpenSettingsCommand { get; }
    internal event Action? SettingsRequested;
    internal event Action? DisplaysChanged;
    internal ICommand InspectScreenCommand { get; }
    internal IReadOnlyCollection<string> DisplaySelection => model.Settings.TargetDisplays
        ?? throw new InvalidOperationException("The studio monitor selection has not been initialized.");

    internal StudioController(StudioModel model, MainWindow window, FrameworkElement surface,
        Func<Task<bool>> flushSettings, Func<Task> discardSettings, Action<string, string, bool> notify)
    {
        this.model = model; this.window = window; this.surface = surface;
        this.notify = notify;
        recovery = new DesktopEffectRecovery("Water Ripple", () => StartScreen());
        closeSequence = new CloseSequence(
            stop: () =>
            {
                StopScreen();
                model.Pipelines.Flush();
                model.State.StatusMessage = "Saving settings before closing…";
            },
            flush: flushSettings,
            close: () =>
            {
                model.State.IsExiting = true;
                Dispose();
                window.Close();
            },
            failed: () =>
            {
                ActivateExistingInstance();
                model.State.StatusMessage = "Settings could not be saved. The effect is stopped; close again to retry.";
            }, discard: discardSettings);
        captureConsent = new CaptureConsentService(model.State);
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        window.AppWindow.Closing += MainWindowClosing;
        RestartCommand = new DelegateCommand(CheckCapabilities);
        OpenSettingsCommand = new DelegateCommand(OpenSettings);
        InspectScreenCommand = new DelegateCommand(InspectScreen);
        input = new ScreenEffectInput(hwnd, window.DispatcherQueue, () => StopScreen("Stopped by global shortcut."),
            DisplayTopologyChanged, AddClick, reason => StopScreen(reason));
        connectedDisplays = DisplayTarget.GetConnected().ToArray();
        // On first launch, select the studio monitor once and persist its identity across reconnects.
        model.Settings.TargetDisplays ??= DisplayTarget.GetStudioDisplay(connectedDisplays, hwnd)?.Identifiers ?? [];

        diagnostics = new StudioDiagnostics(model.State, window.DispatcherQueue);
        performanceTimer = window.DispatcherQueue.CreateTimer();
        performanceTimer.Interval = TimeSpan.FromSeconds(1);
        performanceTimer.Tick += PerformanceTick;
        performanceTimer.Start();
        emergencyShortcut = new EmergencyShortcut(model.Settings.EmergencyShortcutEnabled, status =>
            window.DispatcherQueue.TryEnqueue(() => model.State.EmergencyShortcutStatus = status));
        gpuJokeTimer = window.DispatcherQueue.CreateTimer();
        gpuJokeTimer.IsRepeating = false;
        gpuJokeTimer.Tick += ShowGpuJoke;
        if (model.Settings.ShowGpuJokes)
        {
            gpuJokeTimer.Interval = TimeSpan.FromMinutes(2);
            gpuJokeTimer.Start();
        }
        model.Settings.PropertyChanged += EmergencyShortcutChanged;
        model.Settings.PropertyChanged += SettingsChanged;
        SuiteSettings.RecoveryChanged += RecoverySettingsChanged;
    }

    private bool initialized;
    private long stopRequests;
    internal void SurfaceLoaded()
    {
        if (initialized || model.State.IsClosing) return;
        initialized = true;
        CheckCapabilities();
#if DEBUG
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--exercise-overlay") >= 0)
            _ = ExerciseOverlayAsync();
#endif
    }

    private void CheckCapabilities()
    {
        try
        {
            model.State.CanApply = false;
            if (!CheckCaptureAccess()) return;
            var displays = SelectedDisplays();
            if (displays.Length == 0)
            {
                model.State.CanApply = true;
                model.State.CapabilityText = NoMonitorStatus();
                return;
            }
            foreach (var display in displays)
            {
                var (hr, caps) = CheckDisplay(display);
                if (hr < 0 || caps.Supported == 0) continue;
                model.State.CanApply = true;
                break;
            }
        }
        catch (Exception ex) { model.State.CanApply = false; Fail("GPU check failed", ex); }
    }

    internal async Task ToggleScreenAsync()
    {
        if (model.State.EffectEnabled) { StopScreen(); return; }
        recovery.Reset();
        if (closeSequence.IsPending || model.State.IsClosing || model.State.IsCaptureConsentOpen || model.State.IsSettingsOpen) return;
        long priorStops = stopRequests;
        await captureConsent.EnsureAsync(((FrameworkElement)window.Content).XamlRoot);
        if (priorStops != stopRequests || model.State.IsClosing || model.State.EffectEnabled) return;
        StartScreen();
    }

    private bool CanStartFromLauncher => model.State.CanApply && !model.State.IsClosing &&
        !closeSequence.IsPending && !model.State.IsSettingsOpen && !model.State.IsCaptureConsentOpen;

    internal void SetHostedEffect(bool enabled)
    {
        if (enabled && !model.State.EffectEnabled && !model.State.CanApply) CheckCapabilities();
        if (!enabled) { StopScreen(); return; }
        if (!model.State.EffectEnabled && CanStartFromLauncher)
        {
            recovery.Reset();
            StartScreen();
        }
    }

    internal void SetSuspended(bool suspended)
    {
        if (model.State.IsClosing || suspendedForAppearance == suspended) return;
        suspendedForAppearance = suspended;
        if (!model.State.EffectEnabled || closeSequence.IsPending) return;

        bool topologyChanged = false;
        if (suspended)
        {
            // Keep Ctrl+Alt+Esc armed so a stop during the pause cancels the resume.
            input.PauseMouseObservation();
            ReleaseScreenSurfaces();
            lateTicks = 0;
        }
        else
        {
            lastTick = performanceClock.Elapsed.TotalSeconds;
            topologyChanged = RefreshConnectedDisplays();
        }
        ApplyDisplaySelection();
        if (topologyChanged) DisplaysChanged?.Invoke();
    }

    private bool CheckCaptureAccess()
    {
        model.State.CaptureAllowed = Native.SetWindowDisplayAffinity(hwnd, 0);
        if (!model.State.CaptureAllowed) model.State.CapabilityText = "Desktop capture is unavailable.";
        return model.State.CaptureAllowed;
    }

    private void StartScreen(bool atSignIn = false)
    {
        if (closeSequence.IsPending || model.State.IsClosing) return;
        if (!model.State.CaptureAllowed) { StopScreen("Desktop capture is unavailable."); return; }
        generation++;
        model.State.EffectEnabled = true;
        ApplyDisplaySelection(atSignIn);
        DisplaysChanged?.Invoke();
    }

    private DisplayTarget[] SelectedDisplays() =>
        DisplayTarget.GetSelected(connectedDisplays, DisplaySelection).ToArray();

    private string NoMonitorStatus() => model.Settings.TargetDisplays?.Count == 0 ?
        "No monitors selected." : "No selected monitor is connected.";

    private (int Result, GpuCapabilities Caps) CheckDisplay(DisplayTarget display)
    {
        var bounds = display.Bounds;
        int result = Native.RippleCheckCapabilities(bounds.X, bounds.Y, bounds.Width, bounds.Height, out var caps);
        if (screens.Count == 0 || (result >= 0 && caps.Supported != 0))
        {
            model.State.GpuName = caps.AdapterName ?? "Display GPU";
            model.State.DedicatedVramBytes = caps.DedicatedVideoMemory;
        }
        model.State.CapabilityText = Describe(caps, result);
        return (result, caps);
    }

    private void ApplyDisplaySelection(bool atSignIn = false)
    {
        if (suspendedForAppearance)
        {
            model.State.OverlayPhase = "PausedForAppearance";
            model.State.StatusMessage = "Paused while Windows updates desktop appearance.";
            return;
        }

        applyingDisplaySelection = true;
        try
        {
            var desired = SelectedDisplays().ToDictionary(display => display.Id, StringComparer.OrdinalIgnoreCase);
            foreach (string id in displayFailures.Keys.Where(id => !desired.ContainsKey(id)).ToArray())
                displayFailures.Remove(id);
            foreach (var (id, entry) in screens.ToArray())
            {
                if (desired.TryGetValue(id, out var display) && display.Handle == entry.Display.Handle &&
                    display.Bounds == entry.Display.Bounds) continue;
                screens.Remove(id);
                entry.Session.Dispose();
            }
            if (desired.Count == 0)
            {
                        model.State.CanApply = model.State.CaptureAllowed;
                model.State.CapabilityText = NoMonitorStatus();
            }
            foreach (var (id, display) in desired)
            {
                if (screens.ContainsKey(id) || displayFailures.ContainsKey(id)) continue;
                StartDisplay(display, atSignIn);
            }
            if (screens.Count == 0 && displayFailures.Count > 0) { StopScreen(displayFailures.Values.First()); return; }
            if (screens.Count == 0) input.Stop();
            RefreshScreenState();
            RefreshMetrics();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Apply failed Generation={Generation} HRESULT=0x{HResult:X8}", generation, ex.HResult);
            StopScreen(ex.Message);
        }
        finally { applyingDisplaySelection = false; }
    }

    private void StartDisplay(DisplayTarget display, bool atSignIn)
    {
        ScreenEffectSession? session = null;
        try
        {
            long probeStarted = Stopwatch.GetTimestamp();
            var (hr, caps) = CheckDisplay(display);
            Log.Information("ApplyRequested Generation={Generation} StartupTask={StartupTask} GPU={GPU} DedicatedVRAM={Vram} SharedMemory={SharedMemory} FeatureLevel=0x{FeatureLevel:X} Supported={Supported} Reason={Reason} HRESULT=0x{HResult:X8} ProbeMs={ProbeMs:F1}",
                generation, atSignIn, caps.AdapterName, caps.DedicatedVideoMemory, caps.SharedSystemMemory, caps.FeatureLevel, caps.Supported, caps.Reason, hr,
                Stopwatch.GetElapsedTime(probeStarted).TotalMilliseconds);
            if (hr < 0 || caps.Supported == 0)
            {
                displayFailures[display.Id] = $"{display.Label} · {model.State.CapabilityText}";
                return;
            }
            model.State.CanApply = true;
            if ((caps.Left, caps.Top, caps.Width, caps.Height) != display.Bounds)
            {
                displayFailures[display.Id] = $"{display.Label} · The display configuration changed. Turn this monitor on again.";
                return;
            }
            input.Start();
            session = new ScreenEffectSession(model.Settings, caps, _ => RefreshScreenState(),
                (closed, reason, recoverable) => DisplayStopped(display, closed, reason, recoverable), RefreshMetrics);
            screens.Add(display.Id, (display, session));
            session.Start();
        }
        catch (Exception ex)
        {
            screens.Remove(display.Id);
            session?.Dispose();
            displayFailures[display.Id] = $"{display.Label} · {ex.Message}";
            Log.Error(ex, "Display overlay failed Generation={Generation} HRESULT=0x{HResult:X8}", generation, ex.HResult);
        }
    }

    private void DisplayStopped(DisplayTarget display, ScreenEffectSession session, string reason, bool recoverable)
    {
        if (!screens.TryGetValue(display.Id, out var entry) || !ReferenceEquals(entry.Session, session)) return;
        screens.Remove(display.Id);
        reason = $"{display.Label} · {(reason.Length == 0 ? "The overlay closed." : reason)}";
        displayFailures[display.Id] = reason;
        if (applyingDisplaySelection) return;
        if (recoverable) { PauseForRecovery(reason); return; }
        if (screens.Count == 0) { StopScreen(reason); return; }
        RefreshScreenState();
        RefreshMetrics();
    }

    private void RefreshScreenState()
    {
        var active = screens.Values;
        int ready = active.Count(entry => entry.Session.CaptureValid);
        bool valid = ready > 0;
        bool visible = active.Any(entry => entry.Session.OverlayVisible);
        bool inspecting = active.Any(entry => entry.Session.InspectionVisible);
        model.State.IsScreenEffectActive = active.Count > 0;
        model.State.IsCaptureValid = valid;
        model.State.ScreenOverlayVisible = visible;
        model.State.ActiveWaveCount = active.Sum(entry => entry.Session.ActiveWaveCount);
        model.State.OverlayPhase = visible ? "VisibleWithValidCapture" : valid ? "PresentedByCrt" :
            active.Count > 0 ? "WaitingForValidCapture" : "Inactive";
        if (inspecting) model.State.StatusMessage = "Capture paused for screenshot inspection (20 seconds).";
        else if (displayFailures.Count > 0) model.State.StatusMessage = displayFailures.Values.First();
        else if (active.Count == 0) model.State.StatusMessage = NoMonitorStatus();
        else if (!valid) model.State.StatusMessage = "Waiting for screen frames…";
        else if (ready < active.Count) model.State.StatusMessage = $"Water Ripple is active on {ready} of {active.Count} monitors.";
        else model.State.StatusMessage = ready == 1 ? "Water Ripple effect is active." :
            $"Water Ripple is active on {ready} monitors.";
        if (active.Count == 0) announcedEffect = false;
        if (valid && !announcedEffect)
        {
            announcedEffect = true;
            NotifyEffect("Ripple effect on", "The screen effect is active.");
        }
    }

    private void RefreshMetrics()
    {
        var metrics = screens.Values.Select(entry => entry.Session.LastMetrics).OfType<ScreenSessionMetrics>().ToArray();
        if (metrics.Length == 0) diagnostics.ClearCapture();
        else diagnostics.Observe(metrics);
    }

    private void AddClick(int x, int y)
    {
        foreach (var entry in screens.Values)
            if (entry.Session.AddClick(x, y)) break;
    }

    private void InspectScreen()
    {
        var current = DisplayTarget.GetStudioDisplay(connectedDisplays, hwnd);
        var sessions = screens.Values.ToArray();
        var chosen = sessions.FirstOrDefault(entry => StringComparer.OrdinalIgnoreCase.Equals(entry.Display.Id, current?.Id) &&
            entry.Session.CaptureValid).Session ??
            sessions.FirstOrDefault(entry => entry.Session.CaptureValid).Session;
        if (chosen is null) return;
        foreach (var entry in sessions)
            if (!ReferenceEquals(entry.Session, chosen)) entry.Session.EndInspection();
        chosen.InspectCapture();
    }

    private void DisplayTopologyChanged()
    {
        if (!RefreshConnectedDisplays()) return;
        if (model.State.EffectEnabled) ApplyDisplaySelection();
        else CheckCapabilities();
        DisplaysChanged?.Invoke();
    }

    private bool RefreshConnectedDisplays()
    {
        var current = DisplayTarget.GetConnected().ToArray();
        if (connectedDisplays.Length == current.Length && connectedDisplays.Zip(current).All(pair =>
            pair.First.Handle == pair.Second.Handle && pair.First.Bounds == pair.Second.Bounds &&
            pair.First.Label == pair.Second.Label && pair.First.Details == pair.Second.Details &&
            pair.First.Identifiers.SequenceEqual(pair.Second.Identifiers, StringComparer.OrdinalIgnoreCase))) return false;
        connectedDisplays = current;
        return true;
    }

    internal void StopScreen(string reason = "")
    {
        ++stopRequests;
        CancelRecovery();
        bool hadEffect = model.State.IsScreenEffectActive || screens.Count > 0 || announcedEffect;
        input.Stop();
        announcedEffect = false;
        displayFailures.Clear();
        model.State.EffectEnabled = false;
        model.State.OverlayPhase = "Closed";
        ReleaseScreenSurfaces();
        Log.Information("ScreenStopped Generation={Generation} ReportedFailure={ReportedFailure}", generation, reason.Length > 0);
        model.State.StatusMessage = reason.Length > 0 ? reason : "Screen effect stopped.";
        if (hadEffect) NotifyEffect("Ripple effect off", model.State.StatusMessage);
    }

    private void ReleaseScreenSurfaces()
    {
        var active = screens.Values.ToArray();
        screens.Clear();
        model.State.IsScreenEffectActive = false;
        model.State.ScreenOverlayVisible = false;
        model.State.IsCaptureValid = false;
        model.State.ActiveWaveCount = 0;
        foreach (var entry in active) entry.Session.Dispose();
        diagnostics.ClearCapture();
    }

    private void NotifyEffect(string title, string message)
    {
        try { notify(title, message, false); }
        catch (Exception ex) { Log.Warning(ex, "Ripple notification unavailable"); }
    }

    private void SettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        Log.Debug("Setting changed {Property}", e.PropertyName);
        if (e.PropertyName == nameof(AppSettings.TargetDisplays))
        {
            if (model.State.EffectEnabled) ApplyDisplaySelection();
            else CheckCapabilities();
        }
        if (e.PropertyName == nameof(AppSettings.ShowGpuJokes) && !model.Settings.ShowGpuJokes) gpuJokeTimer.Stop();
    }

    private void RecoverySettingsChanged()
    {
        if (SuiteSettings.AutomaticRecovery || !recovery.Pending) return;
        CancelRecovery();
        model.State.StatusMessage = "Automatic recovery cancelled. The effect remains stopped.";
    }

    private void ShowGpuJoke(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (model.State.IsClosing || closeSequence.IsPending || !model.Settings.ShowGpuJokes) return;
        try { notify("Water Ripple · That's a joke", GpuJokes.Caption(0), true); }
        catch (Win32Exception ex) { Log.Debug(ex, "GPU joke notification unavailable"); }
    }

    private void CancelRecovery() => recovery.Cancel();

    private void PauseForRecovery(string reason)
    {
        StopScreen(reason);
        if (recovery.Pause(SuiteSettings.AutomaticRecovery, SuiteSettings.RecoveryDelay))
        {
            model.State.StatusMessage = reason + " Waiting for coordinated recovery.";
        }
        else if (SuiteSettings.AutomaticRecovery && !recovery.Available)
            model.State.StatusMessage = reason + " Automatic recovery is unavailable; enable the effect manually.";
    }

    private void PerformanceTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        double now = performanceClock.Elapsed.TotalSeconds;
        double elapsed = lastTick == 0 ? 1 : now - lastTick;
        lastTick = now;
        if (screens.Count > 0)
        {
            lateTicks = elapsed > 2 ? lateTicks + 1 : 0;
            if (elapsed > 4 || lateTicks >= 2)
            {
                lateTicks = 0;
                PauseForRecovery("Paused for performance.");
            }
        }
        bool running = suspendedForAppearance ? model.State.EffectEnabled : screens.Count > 0;
        recovery.Tick(!suspendedForAppearance && !model.State.IsClosing && !closeSequence.IsPending &&
            !model.State.IsSettingsOpen && !model.State.IsCaptureConsentOpen, running);
        model.State.AllEffectsEnabled = recovery.AllEnabled;
        model.State.AnyEffectsEnabled = recovery.AnyEnabled;
        model.State.CoordinationAvailable = recovery.Available;
        if (recovery.Pending && !recovery.Available)
        {
            CancelRecovery();
            model.State.StatusMessage = "Automatic recovery is unavailable; enable the effect manually.";
        }
    }
    private void OpenSettings()
    {
        if (model.State.IsClosing || model.State.IsSettingsOpen) return;
        model.State.IsSettingsOpen = true;
        try
        {
            if (!model.State.IsClosing) SettingsRequested?.Invoke();
        }
        catch (Exception ex) { Fail("Settings could not be opened", ex); }
        finally { model.State.IsSettingsOpen = false; }
    }

    private void MainWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (model.State.IsExiting) return;
        args.Cancel = true;
        if (!closeSequence.IsPending && !model.State.IsSettingsOpen && !model.State.IsCaptureConsentOpen)
            sender.Hide();
    }

    internal void ActivateExistingInstance()
    {
        if (model.State.IsClosing) return;
        window.Reveal();
    }

    private async void ExitApp() => await QuitAsync();

    internal async Task QuitAsync()
    {
        if (closeFailureOpen || closeSequence.IsPending) return;
        try
        {
            while (!await closeSequence.TryCloseAsync())
            {
                closeFailureOpen = true;
                ContentDialogResult result;
                try
                {
                    ActivateExistingInstance();
                    result = await new ContentDialog
                    {
                        Title = "Settings could not be saved",
                        Content = "The effect is stopped. You can retry, keep Ripple open, or discard unsaved preferences and close.\n\n" + model.State.PersistenceError,
                        PrimaryButtonText = "Retry", SecondaryButtonText = "Close without saving", CloseButtonText = "Keep open",
                        DefaultButton = ContentDialogButton.Close, RequestedTheme = ((FrameworkElement)window.Content).ActualTheme,
                        XamlRoot = ((FrameworkElement)window.Content).XamlRoot,
                    }.ShowAsync();
                }
                finally { closeFailureOpen = false; }
                if (result == ContentDialogResult.Secondary)
                {
                    await closeSequence.DiscardAndCloseAsync();
                    return;
                }
                if (result != ContentDialogResult.Primary) return;
            }
        }
        catch (Exception error) { Fail("Could not close Ripple", error); }
    }

#if DEBUG
    private async Task ExerciseOverlayAsync()
    {
        try
        {
            StopScreen();
            for (int i = 1; i <= 3; i++)
            {
                StartScreen();
                await Task.Delay(1600);
                if (!model.State.IsScreenEffectActive || !model.State.IsCaptureValid)
                    throw new InvalidOperationException($"Overlay cycle {i} failed to present valid pixels: {model.State.StatusMessage}");
                StopScreen();
                await Task.Delay(700);
                if (model.State.IsScreenEffectActive || model.State.ScreenOverlayVisible)
                    throw new InvalidOperationException($"Overlay cycle {i} did not stop");
                using var process = Process.GetCurrentProcess(); process.Refresh();
                Console.WriteLine($"PASS overlay cycle {i}; private={process.PrivateMemorySize64 / 1048576} MiB; phase={model.State.OverlayPhase}");
            }
            Log.Information("Overlay cycle checks passed");
            window.AppWindow.Hide();
            if (window.AppWindow.IsVisible) throw new InvalidOperationException("The panel did not hide.");
            ActivateExistingInstance();
            if (!window.AppWindow.IsVisible) throw new InvalidOperationException("The panel did not reopen.");
        }
        catch (Exception ex) { Environment.ExitCode = 1; Console.Error.WriteLine(ex); Log.Error(ex, "Overlay cycle checks failed"); }
        finally { ExitApp(); }
    }
#endif
    internal bool HandleKey(VirtualKey key)
    {
        switch (key)
        {
            case VirtualKey.F7: _ = ToggleScreenAsync(); return true;
            case VirtualKey.F8: OpenSettings(); return true;
            case VirtualKey.Escape: if (model.State.EffectEnabled) StopScreen(); else window.Close(); return true;
            default: return false;
        }
    }
    private void Fail(string operation, Exception ex)
    {
        Log.Error(ex, "{Operation} Generation={Generation} Phase={Phase} HRESULT=0x{HResult:X8}", operation, generation, model.State.OverlayPhase, ex.HResult);
        model.State.StatusMessage = operation + ": " + ex.Message;
    }
    private static string Describe(GpuCapabilities caps, int hr)
    {
        double dedicatedGb = caps.DedicatedVideoMemory / 1000000000.0;
        double sharedGb = caps.SharedSystemMemory / 1000000000.0;
        string prefix = $"{caps.AdapterName}\nGPU memory: {dedicatedGb + sharedGb:F2} GB combined ({dedicatedGb:F2} GB dedicated + {sharedGb:F2} GB shared). Minimum: 4 GB.";
        if (hr < 0) return prefix + $"\nGPU check failed (0x{hr:X8}).";
        return prefix + (caps.Supported != 0 ? " · screen effect available" : caps.Reason switch
        {
            1 => "\nNot enough graphics memory: at least 4 GB of combined dedicated and shared memory is required.",
            2 => "\nA hardware GPU is required.", 3 => "\nDirect3D feature level 11.0 is required.",
            _ => "\nDesktop capture is unavailable."
        });
    }
    private void EmergencyShortcutChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.EmergencyShortcutEnabled))
        {
            model.State.EmergencyShortcutStatus = "Updating emergency shortcut…";
            emergencyShortcut.SetEnabled(model.Settings.EmergencyShortcutEnabled);
        }
    }

    public void Dispose()
    {
        if (model.State.IsClosing) return;
        model.State.IsClosing = true;
        window.AppWindow.Closing -= MainWindowClosing;
        model.Settings.PropertyChanged -= EmergencyShortcutChanged;
        emergencyShortcut.Dispose();
        gpuJokeTimer.Stop();
        gpuJokeTimer.Tick -= ShowGpuJoke;
        model.Settings.PropertyChanged -= SettingsChanged;
        SuiteSettings.RecoveryChanged -= RecoverySettingsChanged;
        performanceTimer.Stop();
        performanceTimer.Tick -= PerformanceTick;
        recovery.Dispose();
        diagnostics.Dispose();
        StopScreen(); input.Dispose(); model.Pipelines.Dispose();

    }
}
internal static partial class Native
{
    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)] internal static extern int MessageBox(IntPtr hwnd, string message, string title, uint flags);
}
