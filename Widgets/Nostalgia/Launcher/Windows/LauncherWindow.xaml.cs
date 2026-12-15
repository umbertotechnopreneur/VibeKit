// SPDX-License-Identifier: MIT
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Tools.Widgets;

namespace VibeWare.Nostalgia;

public sealed partial class LauncherWindow : Window
{
    private static readonly TimeSpan AppearanceQuietPeriod = TimeSpan.FromSeconds(1);
    private readonly List<EffectRow> rows = [];
    private readonly DispatcherQueueTimer timer;
    private readonly DispatcherQueueTimer appearanceTimer;
    private readonly DesktopAppearanceWatcher appearanceWatcher;
    private readonly WidgetTrayIcon tray;
    private SuiteSettingsWindow? settings;
    private long lastAppearanceChange;
    private bool effectsSuspended;
    private bool quitting, canClose, restoredAtSignIn;

    public LauncherWindow()
    {
        InitializeComponent();
        Title = "Nostalgia";
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Nostalgia.ico");
        AppWindow.SetIcon(icon);
        EffectStudioLayout.Initialize(this, Surface, Title, "Nostalgia", width: 570, height: 550);
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsMaximizable = false;

        (string Id, string Name, string Tagline, Func<HostedEffect> Create)[] products =
        [
            ("RetroTerminal", "Retro Terminal", "Fosfori e scanline sul desktop", RetroStudio.HostedStudio.Create),
            ("Vignette", "Vignette", "Una cornice morbida per lo schermo", Vignette.HostedStudio.Create),
            ("WaterRipple", "Water Ripple", "Un’onda a ogni clic", () => WaterRipple.HostedStudio.Create(Notify)),
            ("CrtDegauss", "CRT Degauss", "Il brivido del tubo catodico", CrtDegauss.HostedStudio.Create),
            ("RetroSound", "Retro Sound", "Il suono del disco meccanico", RetroSound.HostedStudio.Create),
        ];
        foreach (var (id, name, tagline, create) in products)
        {
            var row = new EffectRow(id, name, create, () => effectsSuspended);
            rows.Add(row);
            AddRow(row, tagline);
        }

        var menu = new WidgetTrayMenu(this, items =>
        {
            items.Add("Apri Nostalgia", Reveal);
            items.Separator();
            foreach (var row in rows)
                items.Toggle(row.Name, row.Active, !quitting, () => SetEffect(row, !row.Active));
            items.Separator();
            items.Add("Disattiva tutti gli effetti", DesktopEffectCommands.DisableAll);
            items.Add("Esci", () => _ = QuitAsync());
        });
        // Water Ripple's old tray received the desktop broadcast. The other modules
        // already handle it through their own Win32 window procedures.
        tray = new WidgetTrayIcon(this, Title, icon, menu, Reveal, enabled =>
        {
            var ripple = rows.Find(row => row.Id == "WaterRipple");
            if (!quitting && ripple?.Session is { IsClosed: false } session) session.SetActive(enabled);
        });
        try { tray.Show(); }
        catch (Win32Exception error) { Serilog.Log.Warning(error, "Nostalgia tray is unavailable"); }

        AppWindow.Closing += (sender, args) =>
        {
            if (canClose) return;
            args.Cancel = true;
            if (quitting) return;
            if (tray.IsVisible) sender.Hide();
            else _ = QuitAsync();
        };
        Surface.Loaded += (_, _) => SplashLayer.Visibility = Visibility.Collapsed;

        timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(500);
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        appearanceTimer = DispatcherQueue.CreateTimer();
        appearanceTimer.IsRepeating = false;
        appearanceTimer.Tick += (_, _) => ResumeEffectsAfterAppearanceChange();
        appearanceWatcher = new DesktopAppearanceWatcher(this, OnDesktopAppearanceChanged);
        Closed += (_, _) =>
        {
            settings?.Close();
            appearanceWatcher.Dispose();
            appearanceTimer.Stop();
            timer.Stop();
            tray.Dispose();
        };
    }

    internal bool HasTray => tray.IsVisible;

    private void Notify(string title, string message, bool silent) => tray.Notify(title, message, silent);

    internal void Reveal()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Refresh();
        Activate();
    }

    private void Refresh()
    {
        if (quitting) return;
        foreach (var row in rows) row.Update();
    }

    private void OnDesktopAppearanceChanged()
    {
        if (canClose) return;
        lastAppearanceChange = Stopwatch.GetTimestamp();
        SetEffectsSuspended(true);
        appearanceTimer.Stop();
        appearanceTimer.Interval = AppearanceQuietPeriod;
        appearanceTimer.Start();
    }

    private void ResumeEffectsAfterAppearanceChange()
    {
        if (quitting || canClose || !effectsSuspended) return;
        TimeSpan remaining = AppearanceQuietPeriod - Stopwatch.GetElapsedTime(lastAppearanceChange);
        appearanceTimer.Stop();
        if (remaining > TimeSpan.Zero)
        {
            appearanceTimer.Interval = remaining < TimeSpan.FromMilliseconds(1)
                ? TimeSpan.FromMilliseconds(1) : remaining;
            appearanceTimer.Start();
            return;
        }
        SetEffectsSuspended(false);
    }

    private void SetEffectsSuspended(bool suspended)
    {
        if (effectsSuspended == suspended) return;
        effectsSuspended = suspended;
        // Release the CRT pulse before removing the presentation windows it can target.
        var orderedRows = suspended ? rows.AsEnumerable().Reverse() : rows;
        foreach (var row in orderedRows)
        {
            try { row.Session?.SetSuspended(suspended); }
            catch (Exception error)
            {
                Serilog.Log.Warning(error, "Could not set appearance suspension for {Effect}", row.Id);
            }
        }
    }

    internal void StopEffects()
    {
        foreach (var row in rows)
        {
            try { row.SetActive(false); }
            catch (Exception error) { Serilog.Log.Warning(error, "Could not stop {Effect}", row.Id); }
        }
    }

    internal async Task QuitAsync()
    {
        if (quitting) return;
        quitting = true;
        try
        {
            foreach (var row in rows)
            {
                if (row.Session is not { IsClosed: false } session) continue;
                await session.CloseAsync();
                if (session.IsClosed) continue;
                Reveal();
                Notice($"Chiudi il pannello di {row.Name} per uscire da Nostalgia.");
                return;
            }
            canClose = true;
            Close();
        }
        catch (Exception error)
        {
            Serilog.Log.Error(error, "Could not close Nostalgia");
            Reveal();
            Notice("Impossibile chiudere Nostalgia. Riprova.");
        }
        finally
        {
            quitting = false;
            ResumeEffectsAfterAppearanceChange();
        }
    }

    private void UpdateWebsiteLink(object sender, SizeChangedEventArgs args)
    {
        WebsiteLink.Visibility = Visibility.Visible;
        WebsiteLink.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        if (WebsiteLink.DesiredSize.Width > args.NewSize.Width) WebsiteLink.Visibility = Visibility.Collapsed;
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
        row.Switch.Toggled += (_, _) =>
        {
            if (!row.Syncing) SetEffect(row, row.Switch.IsOn);
        };
        Grid.SetColumn(row.Switch, 2);
        grid.Children.Add(row.Switch);

        var toggle = new MenuFlyoutItem();
        var open = new MenuFlyoutItem { Text = "Apri pannello", Icon = new SymbolIcon(Symbol.Setting) };
        var menu = new MenuFlyout();
        menu.Items.Add(toggle);
        menu.Items.Add(open);
        menu.Opening += (_, _) =>
        {
            toggle.Text = row.Active ? "Disabilita" : "Abilita";
            toggle.Icon = new SymbolIcon(row.Active ? Symbol.Stop : Symbol.Play);
        };
        toggle.Click += (_, _) => SetEffect(row, !row.Active);
        open.Click += (_, _) =>
        {
            if (quitting) return;
            try { row.Open(); }
            catch (Exception error)
            {
                Serilog.Log.Warning(error, "Could not open {Effect}", row.Id);
                Notice($"Impossibile aprire il pannello di {row.Name}.");
            }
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
        row.Update();
    }

    private bool SetEffect(EffectRow row, bool enable, bool remember = true)
    {
        if (quitting) return false;
        try
        {
            row.SetActive(enable);
            if (row.Active != enable)
            {
                Notice($"Impossibile {(enable ? "attivare" : "disattivare")} {row.Name}. Apri il pannello per verificare lo stato.");
                return false;
            }
            if (remember)
            {
                try { LauncherEffectPreferences.Save(row.Id, enable); }
                catch (Exception error) when (IsPreferenceFailure(error))
                {
                    Notice($"Impossibile salvare lo stato di {row.Name} per il prossimo accesso.");
                }
            }
            return true;
        }
        catch (Exception error)
        {
            Serilog.Log.Warning(error, "Could not change {Effect}", row.Id);
            Notice($"Impossibile completare l’operazione per {row.Name}.");
            return false;
        }
        finally { row.Update(); }
    }

    internal void RestoreAtSignIn()
    {
        if (restoredAtSignIn || quitting || !ReadStartup().Enabled) return;
        restoredAtSignIn = true;
        var failed = new List<string>();
        foreach (var row in rows)
        {
            try
            {
                if (LauncherEffectPreferences.Read(row.Id) is true && !SetEffect(row, true, remember: false))
                    failed.Add(row.Name);
            }
            catch (Exception error) when (IsPreferenceFailure(error)) { failed.Add(row.Name); }
        }
        if (failed.Count > 0) Notice("Ripristino non riuscito per " + string.Join(", ", failed) + ".");
    }

    private void OpenSettings(object sender, RoutedEventArgs args)
    {
        if (quitting) return;
        if (settings is null)
        {
            settings = new SuiteSettingsWindow(SetStartup);
            settings.Closed += (_, _) => settings = null;
        }
        settings.Reveal();
    }

    private void SetStartup(bool enabled)
    {
        if (enabled)
            foreach (var row in rows) LauncherEffectPreferences.Seed(row.Id, row.Active);
        App.SignIn.SetEnabled(enabled);
        if (App.SignIn.Read().Enabled != enabled)
            throw new IOException("Windows did not confirm the startup change.");
    }

    internal static (bool Enabled, bool Available, bool Blocked) ReadStartup()
    {
        try
        {
            var state = App.SignIn.Read();
            return (state.Enabled, !state.Blocked, state.Blocked);
        }
        catch (Exception error) when (IsPreferenceFailure(error)) { return (false, false, false); }
    }

    private void Notice(string message)
    {
        Feedback.Severity = InfoBarSeverity.Warning;
        Feedback.Message = message;
        Feedback.IsOpen = true;
    }

    internal static bool IsPreferenceFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidOperationException or SecurityException
            or TimeoutException or Win32Exception;

    private sealed class EffectRow(string id, string name, Func<HostedEffect> create, Func<bool> effectsSuspended)
    {
        internal string Id { get; } = id;
        internal string Name { get; } = name;
        internal HostedEffect? Session { get; private set; }
        internal bool Active => Session?.IsActive == true;
        internal bool Syncing { get; private set; }
        internal ToggleSwitch Switch { get; set; } = null!;

        private HostedEffect GetSession()
        {
            if (Session is { IsClosed: false } session) return session;
            Session = create();
            if (effectsSuspended()) Session.SetSuspended(true);
            return Session;
        }

        internal void Open() => GetSession().Reveal();

        internal void SetActive(bool enabled)
        {
            if (enabled) GetSession().SetActive(true);
            else if (Session is { IsClosed: false } session) session.SetActive(false);
        }

        internal void Update()
        {
            Syncing = true;
            try { Switch.IsOn = Active; }
            finally { Syncing = false; }
        }
    }
}
