/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; reusable presentation of the chat context and reported token usage
 * Human guidance: separate chat statistics while keeping compact and expanded information consistent
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Projects one assistant budget into the pinned meter, expanded breakdown and latest reported usage.</summary>
internal sealed class WindowsAiStatistics
{
    private readonly TextBlock _context = Text("AssistantHeadingStyle");
    private readonly TextBlock _contextNumbers = Text("AssistantNoteStyle");
    private readonly ProgressBar _meter = Meter();
    private readonly TextBlock _emptyContext = Text("AssistantHeadingStyle");
    private readonly TextBlock _inputLabel = Text();
    private readonly TextBlock _reserveLabel = Text();
    private readonly TextBlock _totalLabel = Text();
    private readonly TextBlock _windowLabel = Text();
    private readonly TextBlock _input = Text("AssistantAmountStyle");
    private readonly TextBlock _reserve = Text("AssistantAmountStyle");
    private readonly TextBlock _total = Text("AssistantAmountStyle");
    private readonly TextBlock _window = Text("AssistantAmountStyle");
    private readonly TextBlock _usageHeading = Text();
    private readonly TextBlock _usage = Text("AssistantNoteStyle");

    /// <summary>Shows the next request's occupancy beside the composer.</summary>
    internal FrameworkElement Compact { get; }

    /// <summary>Shows a decorative meter behind the credential gate without exposing conversation data.</summary>
    internal FrameworkElement EmptyCompact { get; }

    /// <summary>Shows how many complete exchanges the next request carries.</summary>
    internal TextBlock History { get; } = Text();

    /// <summary>Shows the input, reserved output, combined budget and selected model's limit.</summary>
    internal FrameworkElement Details { get; }

    /// <summary>Shows provider-reported usage and session totals in a separately collapsible section.</summary>
    internal Expander LastUsage { get; }

    /// <summary>Builds independently mountable compact and detailed views using the shared assistant styles.</summary>
    internal WindowsAiStatistics()
    {
        Compact = CompactView(_context, _contextNumbers, _meter);
        AutomationProperties.SetAutomationId(_meter, "AssistantContextMeter");

        var emptyNumbers = Text("AssistantNoteStyle");
        var emptyMeter = Meter();
        EmptyCompact = CompactView(_emptyContext, emptyNumbers, emptyMeter);
        foreach (var decoration in new FrameworkElement[] { _emptyContext, emptyNumbers, emptyMeter, EmptyCompact })
        {
            AutomationProperties.SetAccessibilityView(decoration, AccessibilityView.Raw);
        }

        var rows = new StackPanel { Spacing = 3, Margin = new Thickness(0, 7, 0, 5) };
        rows.Children.Add(Row(_inputLabel, _input));
        rows.Children.Add(Row(_reserveLabel, _reserve));
        rows.Children.Add(Row(_totalLabel, _total));
        rows.Children.Add(Row(_windowLabel, _window));
        Details = rows;

        LastUsage = new Expander
        {
            Header = _usageHeading,
            Content = _usage,
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        UpdateLabels();
    }

    /// <summary>Refreshes the fixed labels and accessible meter name in the selected application language.</summary>
    internal void UpdateLabels()
    {
        _emptyContext.Text = T("Context");
        AutomationProperties.SetName(_meter, T("Context"));
        _reserveLabel.Text = T("Response reserve");
        _totalLabel.Text = T("Total tokens (input + response)");
        _windowLabel.Text = T("Context window");
        _usageHeading.Text = T("Last request usage");
    }

    /// <summary>Projects the next request estimate or count, and only reveals usage actually reported by the provider.</summary>
    internal void Update(WindowsAiSnapshot state)
    {
        var turns = state.History.Count;
        History.Text = turns == 1 ? T("History · 1 turn") : T("History · {0} turns", Number(turns));

        var input = state.NextUsage;
        var capacity = state.NextCapacity;
        var occupied = (long)input.Input + (capacity?.ResponseTokens ?? 0);
        _context.Text = capacity == null ? T("Context") : T("Context {0}%", Number(capacity.UsedPercent));
        _contextNumbers.Text = capacity == null ? Number(input.Input) : $"{Number(occupied)} / {Number(capacity.ContextWindow)}";
        _meter.Value = Math.Clamp(capacity?.UsedPercent ?? 0, 0, 100);
        _meter.ShowError = capacity?.TooLarge == true;
        AutomationProperties.SetHelpText(_meter, capacity == null
            ? T("Context window unavailable")
            : T("Total tokens (input + response)") + " · " + _contextNumbers.Text);

        _inputLabel.Text = T(input.InputCounted || input.Reported ? "Counted input" : "Estimated input");
        _input.Text = Number(input.Input);
        _reserve.Text = capacity == null ? "—" : Number(capacity.ResponseTokens);
        _total.Text = capacity == null ? "—" : Number(occupied);
        _window.Text = capacity == null ? T("Unavailable") : Number(capacity.ContextWindow);

        var usage = state.Usage;
        LastUsage.Visibility = usage.Reported ? Visibility.Visible : Visibility.Collapsed;
        _usage.Text = usage.Reported
            ? $"{T("Counted input")}: {Number(usage.Input)}\n{T("Output")}: {Number(usage.Output)}" +
                $"  ·  {T("Reasoning")}: {Number(usage.Reasoning)}  ·  {T("Cached")}: {Number(usage.Cached)}" +
                $"\n{T("Session total")}: {Number(state.TotalTokens)}  ·  {T("Requests")}: {Number(state.RequestCount)}"
            : "";
    }

    /// <summary>Pairs the context caption and trailing token count above their shared progress bar.</summary>
    private static StackPanel CompactView(TextBlock caption, TextBlock numbers, ProgressBar meter)
    {
        numbers.TextAlignment = TextAlignment.Right;
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(Row(caption, numbers));
        panel.Children.Add(meter);
        return panel;
    }

    /// <summary>Lets the label use remaining width while keeping its figure on the trailing edge.</summary>
    private static Grid Row(TextBlock label, TextBlock value)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(label);
        Grid.SetColumn(value, 1);
        row.Children.Add(value);
        return row;
    }

    /// <summary>Creates a text element using the application's shared typography.</summary>
    private static TextBlock Text(string style = "AssistantBodyStyle") => new() { Style = (Style)Application.Current.Resources[style] };

    /// <summary>Creates a progress bar using the application's shared context meter appearance.</summary>
    private static ProgressBar Meter() => new() { Style = (Style)Application.Current.Resources["AssistantContextMeterStyle"] };

    /// <summary>Formats a token count or percentage using the current culture's numeric separators.</summary>
    private static string Number(double value) => value.ToString("#,0.#");
}
