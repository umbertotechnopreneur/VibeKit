// SPDX-License-Identifier: MIT
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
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
    private readonly InfoBar error = new() { Severity = InfoBarSeverity.Warning, IsClosable = true };
    private readonly StudioPages pages;
    private bool syncing;

    internal StudioPanel(Studio window)
    {
        this.window = window;
        syncing = true;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        root.Children.Add(StatusBar(status, effect, error));
        var settings = StudioSectionPage("Settings");
        settings.Children.Add(PreferenceRow("Effect", "Enable or disable " + Product + ".", effect));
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

    private FrameworkElement BuildDiagnostics()
    {
        var page = StudioSectionPage("Diagnostics");
        page.Children.Add(RowGroup("Status",
            PreferenceRow("Effect", diagnosticState, new TextBlock()),
            PreferenceRow("All open effects", diagnosticGroup, new TextBlock())));
        return page;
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
