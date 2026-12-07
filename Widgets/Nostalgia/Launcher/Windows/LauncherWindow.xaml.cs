// SPDX-License-Identifier: MIT
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Tools.Widgets;
using Windows.UI.ViewManagement;

namespace VibeWare.Nostalgia;

public sealed partial class LauncherWindow : Window
{
    private static readonly (string Id, string Name, string Tagline)[] Products =
    [
        ("RetroTerminal", "Retro Terminal", "Fosfori e scanline sul desktop"),
        ("Vignette", "Vignette", "Una cornice morbida per lo schermo"),
        ("WaterRipple", "Water Ripple", "Un’onda a ogni clic"),
        ("CrtDegauss", "CRT Degauss", "Il brivido del tubo catodico"),
        ("RetroSound", "Retro Sound", "I suoni dei vecchi PC · Beta")
    ];

    private const string BlockedByWindows = "Avvio automatico disattivato nelle impostazioni di Windows.";
    private readonly List<EffectRow> rows = [];
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherQueueTimer timer;
    private readonly UISettings systemSettings = new();
    private Storyboard? rowTransition;
    private bool refreshing, closing, closed, syncingStartup, effectCommandPending;
    private bool signInHandled, changingStartup;

    public LauncherWindow()
    {
        InitializeComponent();
        Title = "Nostalgia";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nostalgia.ico"));
        EffectStudioLayout.Initialize(this, Surface, Title, "Nostalgia", width: 570, height: 484);
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsMaximizable = false;

        var catalog = ReadCatalog();
        foreach (var (id, name, tagline) in Products)
        {
            catalog.TryGetValue(id, out var filename);
            var row = new EffectRow(id, name, filename);
            rows.Add(row);
            AddRow(row, tagline);
        }

        if (Environment.GetCommandLineArgs().Contains(WindowsSignIn.StartArgument))
            SplashLayer.Visibility = Visibility.Collapsed;
        if (systemSettings.AnimationsEnabled)
            foreach (var card in Effects.Children) card.Opacity = 0;
        Surface.Loaded += PlayEntrance;
        AppWindow.Closing += PlayExit;

        ReadLauncherStartup();
        LaunchAtSignIn.Checked += LauncherStartupChanged;
        LaunchAtSignIn.Unchecked += LauncherStartupChanged;

        timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += async (_, _) => await RefreshAsync();
        timer.Start();
        Activated += async (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated) return;
            ReadLauncherStartup();
            await RefreshAsync();
        };
        Closed += (_, _) =>
        {
            closed = true;
            timer.Stop();
            rowTransition?.Stop();
            lifetime.Cancel();
            lifetime.Dispose();
        };
    }

    internal void Reveal()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
    }

    private void UpdateWebsiteLink(object sender, SizeChangedEventArgs args)
    {
        WebsiteLink.Visibility = Visibility.Visible;
        WebsiteLink.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        if (WebsiteLink.DesiredSize.Width > args.NewSize.Width) WebsiteLink.Visibility = Visibility.Collapsed;
    }

    private async void PlayEntrance(object sender, RoutedEventArgs args)
    {
        Surface.Loaded -= PlayEntrance;
        if (SplashLayer.Visibility == Visibility.Visible)
        {
            try { await Task.Delay(520, lifetime.Token); }
            catch (OperationCanceledException) { return; }
        }
        if (closed || closing) return;
        if (systemSettings.AnimationsEnabled) FadeRows(opening: true);
        else
        {
            foreach (var card in Effects.Children) card.Opacity = 1;
            SplashLayer.Visibility = Visibility.Collapsed;
        }
    }

    private void PlayExit(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!Surface.IsLoaded || SplashLayer.Visibility == Visibility.Visible || !systemSettings.AnimationsEnabled) return;
        args.Cancel = true;
        if (closing) return;
        closing = true;
        FadeRows(opening: false);
    }

    private void FadeRows(bool opening)
    {
        var cards = Effects.Children.ToArray();
        var source = cards.Select(card => card.Opacity).ToArray();
        rowTransition?.Stop();

        double destination = opening ? 1 : 0;
        var transition = new Storyboard();
        for (int i = 0; i < cards.Length; i++)
        {
            // Preserve the visible position of each fade when close interrupts entrance.
            var card = cards[i];
            card.Opacity = source[i];
            int order = opening ? i : cards.Length - 1 - i;
            var fade = new DoubleAnimation
            {
                From = source[i],
                To = destination,
                BeginTime = TimeSpan.FromMilliseconds(order * 45),
                Duration = new Duration(TimeSpan.FromMilliseconds(opening ? 180 : 130))
            };
            Storyboard.SetTarget(fade, card);
            Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));
            transition.Children.Add(fade);
        }

        if (opening && SplashLayer.Visibility == Visibility.Visible)
        {
            var fadeSplash = new DoubleAnimation { From = 1, To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(150)) };
            Storyboard.SetTarget(fadeSplash, SplashLayer);
            Storyboard.SetTargetProperty(fadeSplash, nameof(UIElement.Opacity));
            transition.Children.Add(fadeSplash);
        }

        transition.Completed += (_, _) =>
        {
            if (!ReferenceEquals(rowTransition, transition)) return;
            foreach (var card in cards) card.Opacity = destination;
            SplashLayer.Visibility = Visibility.Collapsed;
            transition.Stop();
            rowTransition = null;
            if (opening) return;
            AppWindow.Closing -= PlayExit;
            Close();
        };
        rowTransition = transition;
        transition.Begin();
    }

    private IReadOnlyDictionary<string, string> ReadCatalog()
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "executables.json"))) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Notice("Il launcher non trova l’elenco degli effetti. Ripara l’installazione di Nostalgia.");
            return new Dictionary<string, string>();
        }
    }

    private void AddRow(EffectRow row, string tagline)
    {
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 6, 10, 6), MinHeight = 66 };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });

        var artwork = new Image
        {
            Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center,
            Source = new BitmapImage(new Uri($"ms-appx:///Assets/{row.Id}.png"))
        };
        grid.Children.Add(artwork);

        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        label.Children.Add(new TextBlock { Text = row.Name, FontWeight = FontWeights.SemiBold, FontSize = 17, TextWrapping = TextWrapping.Wrap });
        label.Children.Add(new TextBlock
        {
            Text = tagline, FontSize = 13, TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["SecondaryTextStyle"]
        });
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        row.Switch = new ToggleSwitch
        {
            MinWidth = 0, OnContent = null, OffContent = null, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(row.Switch, row.Name);
        row.Switch.Toggled += async (_, _) =>
        {
            if (!row.Syncing) await SetEffectAsync(row, row.Switch.IsOn);
        };
        Grid.SetColumn(row.Switch, 2);
        grid.Children.Add(row.Switch);

        var toggle = new MenuFlyoutItem();
        var startup = new ToggleMenuFlyoutItem { Text = "Avvia con Windows" };
        var open = new MenuFlyoutItem { Text = "Apri pannello", Icon = new SymbolIcon(Symbol.Setting) };
        var menu = new MenuFlyout();
        menu.Items.Add(toggle);
        menu.Items.Add(startup);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(open);
        menu.Opening += (_, _) =>
        {
            toggle.Text = row.State == EffectState.On ? "Disabilita" : "Abilita";
            toggle.Icon = new SymbolIcon(row.State == EffectState.On ? Symbol.Stop : Symbol.Play);
            toggle.IsEnabled = row.Switch.IsEnabled;
            open.IsEnabled = row.Installed;
            var state = ReadStartup(row.SignIn);
            bool? managed = null;
            if (ReadStartup(App.SignIn).Enabled)
            {
                try { managed = LauncherEffectPreferences.Read(row.Id); }
                catch (Exception ex) when (IsPreferenceFailure(ex))
                {
                    Notice($"Impossibile leggere la preferenza salvata per {row.Name}.");
                }
            }
            startup.Text = managed.HasValue ? "Avvio con Windows gestito dal launcher" : "Avvia con Windows";
            startup.IsChecked = managed ?? state.Enabled;
            startup.IsEnabled = row.Installed && !managed.HasValue && state.Available;
            ToolTipService.SetToolTip(startup, state.Blocked ? BlockedByWindows : null);
        };
        toggle.Click += async (_, _) => await SetEffectAsync(row, row.State != EffectState.On);
        startup.Click += (_, _) =>
        {
            if (row.SignIn is { } setting) ApplyStartup(setting, startup.IsChecked, row.Name);
        };
        open.Click += (_, _) =>
        {
            try { row.Start("--nostalgia-panel"); }
            catch (Exception ex) when (IsLaunchFailure(ex)) { Notice($"Impossibile aprire il pannello di {row.Name}."); }
        };

        var more = new Button { Content = new SymbolIcon(Symbol.More), Flyout = menu, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(more, $"Opzioni per {row.Name}");
        Grid.SetColumn(more, 3);
        grid.Children.Add(more);
        Effects.Children.Add(new Border
        {
            Child = grid, CornerRadius = new CornerRadius(7),
            Style = (Style)Application.Current.Resources["StudioRowGroupStyle"]
        });
        row.Update(EffectState.Off);
    }

    private async Task RefreshAsync()
    {
        if (refreshing || closing || closed || effectCommandPending) return;
        refreshing = true;
        try
        {
            var token = lifetime.Token;
            await Task.WhenAll(rows.Select(async row =>
            {
                if (row.Busy || !row.Installed) return;
                int revision = row.Revision;
                var state = await EffectControl.ReadAsync(row.Id, token);
                if (closed || row.Busy || row.Revision != revision) return;
                if (state != EffectState.Unavailable) row.Update(state);
                else if (row.State == EffectState.On && !row.IsProcessRunning()) row.Update(EffectState.Off);
            }));
        }
        finally { refreshing = false; }
    }

    private async Task SetEffectAsync(EffectRow row, bool enable)
    {
        if (closed || closing) return;
        if (effectCommandPending || row.Busy || !row.Installed)
        {
            if (!row.Busy) row.Update(row.State);
            return;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(EffectControl.CommandTimeout);
        var token = deadline.Token;
        var expected = enable ? EffectState.On : EffectState.Off;
        effectCommandPending = row.Busy = true;
        row.Revision++;
        row.Switch.IsEnabled = false;
        var confirmed = row.State;

        ContentDialog? dialog = null;
        bool dismissing = false;
        try
        {
            Feedback.IsOpen = false;
            var operation = EffectSwitch.SetAsync(row.Id, enable, row.IsProcessRunning,
                () => row.Start("--nostalgia-background"), token);
            // Fast acknowledgements update the switch directly without flashing a modal.
            await Task.WhenAny(operation, Task.Delay(180, token));
            if (!operation.IsCompleted && !token.IsCancellationRequested && !closing && !closed)
            {
                dialog = CreateProgressDialog(row, enable);
                dialog.Closing += (_, args) => args.Cancel = !dismissing && !closing && !closed;
                _ = dialog.ShowAsync();
            }
            var state = await operation;
            token.ThrowIfCancellationRequested();
            if (closed) return;
            if (state != EffectState.Unavailable) confirmed = state;
            if (state != expected)
                Notice($"Impossibile {(enable ? "attivare" : "disattivare")} {row.Name}. Apri il pannello per verificare lo stato.");
            else
            {
                try { LauncherEffectPreferences.Save(row.Id, enable); }
                catch (Exception ex) when (IsPreferenceFailure(ex))
                {
                    Notice($"Lo stato di {row.Name} è cambiato, ma non è stato possibile salvarlo per il prossimo accesso.");
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!closed && !closing)
                Notice($"Tempo scaduto dopo {EffectControl.CommandTimeout.TotalSeconds:0} secondi. Lo stato di {row.Name} non è stato confermato.");
        }
        catch (Exception ex) when (IsLaunchFailure(ex))
        {
            if (!closed) Notice($"Impossibile completare l’operazione per {row.Name}.");
        }
        finally
        {
            dismissing = true;
            if (dialog is not null && !closed) dialog.Hide();
            effectCommandPending = row.Busy = false;
            if (!closed) row.Update(confirmed);
        }
    }

    private ContentDialog CreateProgressDialog(EffectRow row, bool enable)
    {
        string title = enable ? $"Attivazione di {row.Name}" : $"Disattivazione di {row.Name}";
        var content = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        var heading = new TextBlock { Text = title, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, FontSize = 20, FontWeight = FontWeights.SemiBold };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        content.Children.Add(heading);
        content.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24,
            HorizontalAlignment = HorizontalAlignment.Center });
        content.Children.Add(new TextBlock { Text = "In attesa della risposta dell’effetto…",
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog
        {
            XamlRoot = Surface.XamlRoot,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = content
        };
        dialog.Resources["ContentDialogMinHeight"] = 0.0;
        AutomationProperties.SetName(dialog, title);
        return dialog;
    }

    internal async Task RestoreAtSignInAsync()
    {
        if (signInHandled || closed || closing || !ReadStartup(App.SignIn).Enabled) return;
        signInHandled = true;
        var token = lifetime.Token;
        var pending = new List<(EffectRow Row, bool Enabled)>();
        var failed = new List<string>();
        foreach (var row in rows)
        {
            if (!row.Installed || row.Busy) continue;
            try
            {
                if (LauncherEffectPreferences.Read(row.Id) is not bool enabled) continue;
                row.Busy = true;
                row.Revision++;
                row.Update(row.State);
                pending.Add((row, enabled));
            }
            catch (Exception ex) when (IsPreferenceFailure(ex)) { failed.Add(row.Name); }
        }

        const string progress = "Ripristino degli effetti salvati…";
        if (pending.Any(item => item.Enabled))
        {
            Feedback.Severity = InfoBarSeverity.Informational;
            Feedback.Message = progress;
            Feedback.IsOpen = true;
        }
        // Limit simultaneous WinUI and graphics-engine starts. Each effect gets its
        // full command budget once it reaches the front of the queue.
        using var slots = new SemaphoreSlim(2);
        await Task.WhenAll(pending.Select(async item =>
        {
            var (row, enabled) = item;
            var state = row.State;
            try
            {
                await slots.WaitAsync(token);
                try
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(EffectControl.CommandTimeout);
                    var result = await EffectSwitch.RestoreAsync(row.Id, enabled, row.IsProcessRunning,
                        () => row.Start("--nostalgia-background"), deadline.Token);
                    if (result is EffectState.On or EffectState.Off) state = result.Value;
                    if (result != (enabled ? EffectState.On : EffectState.Off)) failed.Add(row.Name);
                }
                finally { slots.Release(); }
            }
            catch (OperationCanceledException) { if (!token.IsCancellationRequested) failed.Add(row.Name); }
            catch (Exception ex) when (IsLaunchFailure(ex)) { failed.Add(row.Name); }
            finally
            {
                row.Busy = false;
                if (!closed) row.Update(state);
            }
        }));
        if (closed || closing) return;
        if (failed.Count > 0) Notice("Ripristino non riuscito per " + string.Join(", ", failed) + ".");
        else if (Feedback.Message == progress) Feedback.IsOpen = false;
    }

    private async void LauncherStartupChanged(object sender, RoutedEventArgs args)
    {
        if (syncingStartup || changingStartup) return;
        bool enable = LaunchAtSignIn.IsChecked == true;
        changingStartup = true;
        LaunchAtSignIn.IsEnabled = false;
        try
        {
            if (enable)
            {
                var token = lifetime.Token;
                var results = await Task.WhenAll(rows.Where(row => row.Installed).Select(async row =>
                {
                    if (LauncherEffectPreferences.Read(row.Id).HasValue) return true;
                    var state = await EffectControl.ReadAsync(row.Id, token);
                    token.ThrowIfCancellationRequested();
                    if (state == EffectState.Unavailable && row.IsProcessRunning()) return false;
                    LauncherEffectPreferences.Seed(row.Id, state == EffectState.On);
                    return true;
                }));
                if (results.Contains(false))
                {
                    Notice("Un effetto aperto non risponde. Riprova ad attivare l’avvio con Windows.");
                    return;
                }
            }
            if (!closed && !closing) ApplyStartup(App.SignIn, enable, "Nostalgia");
        }
        catch (OperationCanceledException) when (closed || closing) { }
        catch (Exception ex) when (IsPreferenceFailure(ex))
        {
            if (!closed) Notice("Impossibile memorizzare gli effetti per l’avvio con Windows.");
        }
        finally
        {
            changingStartup = false;
            if (!closed) ReadLauncherStartup();
        }
    }

    private void ReadLauncherStartup()
    {
        if (changingStartup) return;
        var state = ReadStartup(App.SignIn);
        syncingStartup = true;
        try
        {
            LaunchAtSignIn.IsChecked = state.Enabled;
            LaunchAtSignIn.IsEnabled = state.Available;
            var help = state.Blocked ? BlockedByWindows : "All’accesso ripristina gli effetti come li hai lasciati nel launcher.";
            ToolTipService.SetToolTip(LaunchAtSignIn, help);
            AutomationProperties.SetHelpText(LaunchAtSignIn, help);
        }
        finally { syncingStartup = false; }
    }

    private static (bool Enabled, bool Available, bool Blocked) ReadStartup(WindowsSignIn? setting)
    {
        if (setting is null) return (false, false, false);
        try
        {
            var state = setting.Read();
            return (state.Enabled, !state.Blocked, state.Blocked);
        }
        catch (Exception ex) when (IsStartupFailure(ex)) { return (false, false, false); }
    }

    private void ApplyStartup(WindowsSignIn setting, bool enabled, string product)
    {
        try
        {
            setting.SetEnabled(enabled);
            if (setting.Read().Enabled == enabled) return;
        }
        catch (Exception ex) when (IsStartupFailure(ex)) { }
        Notice($"Impossibile modificare l’avvio automatico di {product}.");
    }

    private void Notice(string message)
    {
        Feedback.Severity = InfoBarSeverity.Warning;
        Feedback.Message = message;
        Feedback.IsOpen = true;
    }

    private static bool IsLaunchFailure(Exception ex) =>
        ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException or SecurityException;

    private static bool IsStartupFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or SecurityException;

    private static bool IsPreferenceFailure(Exception ex) =>
        IsStartupFailure(ex) || ex is InvalidDataException or TimeoutException or Win32Exception;

    private sealed class EffectRow(string id, string name, string? filename)
    {
        private static readonly int SessionId = GetSessionId();
        private readonly string? executable = !string.IsNullOrWhiteSpace(filename) &&
            filename.Equals(Path.GetFileName(filename), StringComparison.Ordinal) &&
            filename.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", name, filename)) : null;

        internal string Id { get; } = id;
        internal string Name { get; } = name;
        internal bool Installed => File.Exists(executable);
        internal bool Busy { get; set; }
        internal bool Syncing { get; private set; }
        internal int Revision { get; set; }
        internal EffectState State { get; private set; }
        internal ToggleSwitch Switch { get; set; } = null!;
        internal WindowsSignIn? SignIn => executable is null ? null :
            new WindowsSignIn(Id == "RetroSound" ? "VibeWareHardDriveSound" : Name, executable,
                Id == "RetroSound" ? "--autostart" : WindowsSignIn.StartArgument);

        private static int GetSessionId()
        {
            using var current = Process.GetCurrentProcess();
            return current.SessionId;
        }

        internal bool IsProcessRunning()
        {
            if (executable is null) return false;
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
            try
            {
                foreach (var process in processes)
                {
                    try { if (process.SessionId == SessionId) return true; }
                    catch (InvalidOperationException) { } // Exited since the snapshot.
                }
                return false;
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        internal void Update(EffectState state)
        {
            State = state;
            Syncing = true;
            try
            {
                Switch.IsOn = state == EffectState.On;
                Switch.IsEnabled = Installed && !Busy;
            }
            finally { Syncing = false; }
        }

        internal void Start(string? argument = null)
        {
            if (executable is null) throw new FileNotFoundException();
            var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)! };
            if (argument is not null) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
        }
    }
}
