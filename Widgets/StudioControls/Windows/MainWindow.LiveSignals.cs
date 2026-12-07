using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private readonly TextBlock deskSignal = Text(""), deskForecast = Text("");

    private string? CurrentMicrophoneLevel =>
        FreshDeckObs ? service?.GetMicrophoneLevel(state) : null;

    private void RefreshLiveSignals(int? offset)
    {
        string? level = CurrentMicrophoneLevel;
        string? message = level switch
        {
            "low" => "Microphone level low",
            "clip" => "Microphone clipping",
            "ok" => "Microphone level OK",
            "unknown" => "Microphone level unavailable",
            _ => null
        };
        SetReading(deskSignal, message is null ? null : localization.Text(message));
        string? colorKey = level switch
        {
            "clip" => "SystemFillColorCriticalBrush", "low" => "SystemFillColorCautionBrush", _ => null
        };
        if (colorKey is not null && Application.Current.Resources.TryGetValue(colorKey, out object resource)
            && resource is Microsoft.UI.Xaml.Media.Brush brush) deskSignal.Foreground = brush;
        else deskSignal.ClearValue(TextBlock.ForegroundProperty);
        string? forecast = offset is { } seconds
            ? localization.Text("Forecast vs 5:00") + "  " + (seconds < 0 ? "−" : "+") + ClockText(Math.Abs(seconds))
            : null;
        SetReading(deskForecast, forecast);
    }

    private static void SetReading(TextBlock value, string? label)
    {
        value.Visibility = label is null ? Visibility.Collapsed : Visibility.Visible;
        if (label is not null && value.Text != label) value.Text = label;
    }
}
