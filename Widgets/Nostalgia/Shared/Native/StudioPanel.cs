// SPDX-License-Identifier: MIT
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Tools.Widgets;
using static Tools.Widgets.EffectStudioLayout;
using static VibeWare.EffectsStudio.Studio;

namespace VibeWare.EffectsStudio;

internal sealed partial class StudioPanel
{
    private readonly Studio window;
    private readonly Grid root = new();
    private readonly ToggleSwitch effect = new();
    private readonly TextBlock status = new(), diagnosticState = SettingsHint(""), diagnosticGroup = SettingsHint("");
    private readonly ComboBox theme = new() { ItemsSource = new[] { "System", "Light", "Dark" } };
    private readonly ToggleSwitch acrylic = new();
    private readonly InfoBar error = new() { Severity = InfoBarSeverity.Warning, IsClosable = true };
    private readonly StudioPages pages;
    private bool syncing;
    private const string AppearancePath = @"HKEY_CURRENT_USER\Software\VibeWare\" + Identifier + @"\Studio";

    internal StudioPanel(Studio window)
    {
        this.window = window;
        syncing = true;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        root.Children.Add(StatusBar(status, effect, error));
        var settings = StudioSectionPage("Settings");
        settings.Children.Add(AppearanceGroup("Enable or disable " + Product + ".", effect, theme, acrylic));
        AddSettings(settings);
        pages = StandardPages(BuildEffectPage(), BuildProfilePage(), settings, BuildDiagnostics());
        Grid.SetRow(pages, 1);
        root.Children.Add(pages);
        foreach (var scroll in pages.Scrollers) ScrollBarBehavior.HoverScrollBar(scroll, scroll, root);
        pages.Select("Settings");

        var footer = FooterBar(FooterContent(), WidgetFooter.Create(Product, window.ShowAbout));
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        effect.Toggled += (_, _) => Change(() => Native.WidgetEnable(effect.IsOn ? 1 : 0));
        ReadAppearance();
        Initialize(window, root, Product, Identifier);
        syncing = false;
    }

    internal void SelectSettings() => pages.Select("Settings");

    internal void ShowError(string message)
    {
        error.Message = message;
        error.IsOpen = true;
    }

    internal void Refresh(Native.State state, string detail)
    {
        syncing = true;
        try
        {
            effect.IsOn = state.Active != 0;
            if (status.Text != detail)
                status.Text = diagnosticState.Text = detail;
            diagnosticGroup.Text = state.Mixed != 0 ? "Mixed or unavailable" : state.AllEnabled != 0 ? "All enabled" : "All stopped";
            RefreshProduct(state.Active != 0);
        }
        finally { syncing = false; }
    }

    private void Change(Action action)
    {
        if (!syncing) window.Change(action);
    }

    internal static ElementTheme SavedTheme() => ToTheme(Read("Theme", 0, 2));

    private static ElementTheme ToTheme(int value) =>
        value switch { 1 => ElementTheme.Light, 2 => ElementTheme.Dark, _ => ElementTheme.Default };

    private static int Read(string name, int initialValue, int maximum) => Registry.GetValue(AppearancePath, name, null) switch
    {
        null => initialValue,
        int value when value >= 0 && value <= maximum => value,
        _ => throw new InvalidDataException($"Preference '{name}' must be an integer between 0 and {maximum}.")
    };

    private FrameworkElement BuildDiagnostics()
    {
        var page = StudioSectionPage("Diagnostics");
        page.Children.Add(RowGroup("Status",
            PreferenceRow("Effect", diagnosticState, new TextBlock()),
            PreferenceRow("All open effects", diagnosticGroup, new TextBlock())));
        page.Children.Add(Card(DiagnosticAboutActions.Create(Identifier, Product)));
        return page;
    }

    private void ReadAppearance()
    {
        theme.SelectedIndex = Read("Theme", 0, 2);
        acrylic.IsOn = Read("Acrylic", 1, 1) != 0;
        void Apply()
        {
            root.RequestedTheme = ToTheme(theme.SelectedIndex);
            root.ClearValue(Grid.BackgroundProperty);
            try
            {
                window.SystemBackdrop = acrylic.IsOn ? new DesktopAcrylicBackdrop() : null;
                if (window.SystemBackdrop is not null) root.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
            catch (COMException) { window.SystemBackdrop = null; }
        }
        void Save(string name, int value)
        {
            Apply();
            try { Registry.SetValue(AppearancePath, name, value, RegistryValueKind.DWord); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                error.Message = "Could not save the appearance setting.";
                error.IsOpen = true;
            }
        }
        Apply();
        theme.SelectionChanged += (_, _) => Save("Theme", theme.SelectedIndex);
        acrylic.Toggled += (_, _) => Save("Acrylic", acrylic.IsOn ? 1 : 0);
    }

    private static Button Button(string text, Action action)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => action();
        return button;
    }

    private static StackPanel Footnote(string glyph, TextBlock label)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        label.FontSize = 12;
        label.TextWrapping = TextWrapping.Wrap;
        line.Children.Add(label);
        return line;
    }
}
