// SPDX-License-Identifier: MIT
using System.IO;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Tools.Widgets;
using static Tools.Widgets.EffectStudioLayout;

namespace VibeWare.Nostalgia;

internal sealed class SuiteSettingsWindow : Window
{
    private readonly InfoBar feedback = new()
    {
        IsClosable = true, Severity = InfoBarSeverity.Error, Margin = new Thickness(24, 12, 24, 0)
    };
    private readonly ToggleSwitch signIn = new();
    private readonly Action<bool> setStartup;
    private bool updatingStartup;

    internal SuiteSettingsWindow(Action<bool> setStartup)
    {
        this.setStartup = setStartup;
        Title = "Nostalgia – Impostazioni";
        var root = new Grid();
        Initialize(this, root, Title, "Nostalgia.Settings", width: 720, height: 620);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nostalgia.ico"));

        var pages = new StudioPages(
            new StudioPage("Generali", "\uE713", GeneralPage()),
            new StudioPage("Prestazioni", "\uE9D9", PerformancePage()),
            new StudioPage("Diagnostica", "\uE946", DiagnosticsPage()));
        root.Children.Add(feedback);
        Grid.SetRow(pages, 1);
        root.Children.Add(pages);
        foreach (var scroll in pages.Scrollers) ScrollBarBehavior.HoverScrollBar(scroll, scroll, root);
        pages.Select("Generali");
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated) RefreshStartup();
        };
    }

    private FrameworkElement GeneralPage()
    {
        var page = StudioSectionPage("Impostazioni generali");
        var theme = new ComboBox
        {
            ItemsSource = new[] { "Sistema", "Chiaro", "Scuro" },
            SelectedIndex = (int)SuiteSettings.Theme
        };
        var acrylic = new ToggleSwitch { IsOn = SuiteSettings.Acrylic };
        page.Children.Add(RowGroup("Aspetto",
            PreferenceRow("Tema", "Tema di tutte le finestre di Nostalgia.", theme),
            SwitchRow("Sfondo Acrylic", "Usa uno sfondo traslucido.", acrylic)));
        page.Children.Add(RowGroup("Avvio",
            SwitchRow("Avvia con Windows", "Ripristina gli effetti selezionati all’accesso.", signIn)));

        theme.SelectionChanged += (_, _) =>
        {
            if (theme.SelectedIndex < 0 || theme.SelectedIndex == (int)SuiteSettings.Theme) return;
            if (!Save(() => SuiteSettings.SetTheme((ElementTheme)theme.SelectedIndex)))
                theme.SelectedIndex = (int)SuiteSettings.Theme;
        };
        acrylic.Toggled += (_, _) =>
        {
            if (acrylic.IsOn != SuiteSettings.Acrylic && !Save(() => SuiteSettings.SetAcrylic(acrylic.IsOn)))
                acrylic.IsOn = SuiteSettings.Acrylic;
        };
        signIn.Toggled += (_, _) =>
        {
            if (updatingStartup) return;
            Save(() => setStartup(signIn.IsOn));
            RefreshStartup();
        };
        return page;
    }

    private FrameworkElement PerformancePage()
    {
        var page = StudioSectionPage("Prestazioni");
        var recovery = new ToggleSwitch { IsOn = SuiteSettings.AutomaticRecovery };
        var delay = NumberSetting(SuiteSettings.MinRecoveryDelay, SuiteSettings.MaxRecoveryDelay, 10,
            () => SuiteSettings.RecoveryDelay, SuiteSettings.SetRecoveryDelay);
        delay.IsEnabled = SuiteSettings.AutomaticRecovery;
        recovery.Toggled += (_, _) =>
        {
            if (recovery.IsOn != SuiteSettings.AutomaticRecovery && !Save(() => SuiteSettings.SetAutomaticRecovery(recovery.IsOn)))
                recovery.IsOn = SuiteSettings.AutomaticRecovery;
            delay.IsEnabled = SuiteSettings.AutomaticRecovery;
        };
        var animation = NumberSetting(SuiteSettings.MinAnimationFps, SuiteSettings.MaxAnimationFps, 1,
            () => SuiteSettings.AnimationFps, SuiteSettings.SetAnimationFps);
        var capture = NumberSetting(SuiteSettings.MinCaptureFps, SuiteSettings.MaxCaptureFps, 1,
            () => SuiteSettings.CaptureFps, SuiteSettings.SetCaptureFps);

        page.Children.Add(RowGroup("Protezione prestazioni",
            SwitchRow("Ripresa automatica", "Water Ripple, Vignette e Retro Terminal.", recovery),
            PreferenceRow("Ritardo minimo (s)", "La ripresa richiede anche 30 secondi di stabilità.", delay)));
        page.Children.Add(RowGroup("Limiti FPS",
            PreferenceRow("Animazione", "Water Ripple e Retro Terminal.", animation),
            PreferenceRow("Acquisizione", "Water Ripple e Retro Terminal.", capture)));
        return page;
    }

    private static FrameworkElement DiagnosticsPage()
    {
        var page = StudioSectionPage("Diagnostica");
        page.Children.Add(Card(DiagnosticAboutActions.Create("Nostalgia", "Nostalgia")));
        return page;
    }

    private static Grid SwitchRow(string label, string description, ToggleSwitch toggle)
    {
        var row = PreferenceRow(label, description, toggle);
        toggle.OnContent = null;
        toggle.OffContent = null;
        return row;
    }

    private NumberBox NumberSetting(int minimum, int maximum, int step, Func<int> current, Action<int> change)
    {
        var box = new NumberBox
        {
            Minimum = minimum, Maximum = maximum, Value = current(), SmallChange = step,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 126
        };
        box.ValueChanged += (_, args) =>
        {
            if (double.IsFinite(args.NewValue) && Math.Round(args.NewValue) != current())
                Save(() => change((int)Math.Round(args.NewValue)));
            box.Value = current();
        };
        return box;
    }

    internal void Reveal()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        RefreshStartup();
        Activate();
    }

    private void RefreshStartup()
    {
        var state = LauncherWindow.ReadStartup();
        updatingStartup = true;
        try
        {
            signIn.IsEnabled = state.Available;
            signIn.IsOn = state.Enabled;
            string? help = state.Blocked ? "Avvio automatico disattivato nelle impostazioni di Windows." : null;
            ToolTipService.SetToolTip(signIn, help);
            AutomationProperties.SetHelpText(signIn, help ?? "");
        }
        finally { updatingStartup = false; }
    }

    private bool Save(Action write)
    {
        try
        {
            write();
            feedback.IsOpen = false;
            return true;
        }
        catch (Exception error) when (LauncherWindow.IsPreferenceFailure(error))
        {
            Serilog.Log.Warning(error, "Could not save a Nostalgia setting");
            feedback.Message = "Impossibile salvare l’impostazione.";
            feedback.IsOpen = true;
            return false;
        }
    }
}
