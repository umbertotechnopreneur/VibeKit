using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private readonly Button retakeButton = new() { Content = "Mark for retake" };
    private readonly TextBlock retakeReceipt = new()
        { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private bool markingRetake;
    private bool CanMarkRetake => !markingRetake && !closed && service is not null && !stopPending &&
        state is { ConnectionAvailable: true, IsFresh: true, IsRecording: true, IsPaused: false } && AvailableCommands.CanCommand;

    private Button BuildRetakeButton()
    {
        Help(retakeButton, "Save a marker at the current recording time. Keep speaking and review it after the take.");
        retakeButton.Click += async (_, _) => await MarkRetakeAsync();
        return retakeButton;
    }

    private void ShowRetakeReceipt(string text)
    {
        retakeReceipt.Text = text;
        retakeReceipt.Visibility = Visibility.Visible;
    }

    private async Task MarkRetakeAsync()
    {
        if (!CanMarkRetake || service is not { } activeService) return;
        markingRetake = true;
        retakeButton.IsEnabled = false;
        try
        {
            var marker = await activeService.MarkRetakeAsync(lifetime.Token);
            if (!closed && ReferenceEquals(activeService, service))
                ShowRetakeReceipt($"{localization.Text("Retake markers")} · {marker.Count} · {marker.Timecode}\n{marker.Path}");
        }
        catch (OperationCanceledException) when (closed) { }
        catch (ObsConnectionException error) { Offline(error); }
        catch (Exception error) { Fail("record.retake", error); }
        finally { markingRetake = false; if (!closed) retakeButton.IsEnabled = CanMarkRetake; }
    }
}
