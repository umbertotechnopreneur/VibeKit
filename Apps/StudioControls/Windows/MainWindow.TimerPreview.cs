using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using VibeKit.StudioControls.Core;
using global::Windows.Graphics.Imaging;
using global::Windows.Storage;
using global::Windows.Storage.Streams;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private async Task CheckPresenterAsync()
    {
        if (!UiSmoke.Enabled || timerFace == null || timerWindow == null)
            throw new InvalidOperationException("An isolated presenter window is required.");
        await timerFace.VerifyTimeExtensionAsync();
        timerFace.VerifyDigits();
        var prior = liveModel.Preferences.Timer;
        await liveModel.SaveTimerAsync(prior with { Large = true, ShowNote = true, WarningSeconds = 12 }, lifetime.Token);
        var persisted = SettingsStore.Load<StudioPreferences>(Path.Combine(LocalSettings.DirectoryPath, "studio-preferences.json"));
        if (persisted.Timer != liveModel.Preferences.Timer || MinuteClock(7) != "00:07" || MinuteClock(-4) != "+00:04")
            throw new InvalidOperationException("Timer preferences or the minute display did not round-trip.");
        await liveModel.SaveTimerAsync(prior, lifetime.Token);
        // Exercise the last second on the actual presenter, without issuing a record command.
        recordingCue = new RecordCountdown(0, "Preview");
        recordingCue.Begin();
        RecordingCueSeconds = 1;
        try
        {
            RefreshPlayback();
            timerFace.VerifyRecordingCue();
            if (UiSmoke.PreviewDirectory is { } previews)
            {
                languageSelector.SelectedIndex = StudioTranslations.Languages.ToList().FindIndex(item => item.Code == "it");
                timerFace.ApplySize(timerWindow, false);
                RefreshPlayback();
                await Task.Delay(330);
                await SaveElementAsync((FrameworkElement)timerWindow.Content, previews, "timer-recording-cue.png");
            }
        }
        finally
        {
            RecordingCueSeconds = 0;
            recordingCue = null;
            RefreshPlayback();
        }
        if (UiSmoke.PreviewDirectory is not { } directory) return;

        // Exercise the same presenter and playback controls as the shipped window, offline.
        languageSelector.SelectedIndex = StudioTranslations.Languages.ToList().FindIndex(item => item.Code == "it");
        SelectTheme("Light", persist: false);
        var scene = new WorkflowStep(WorkflowLibrary.NewId(), "On the Table", 25);
        var detail = new WorkflowStep(WorkflowLibrary.NewId(), "Detail", 60);
        var flow = new Workflow(WorkflowLibrary.NewId(), "Demo", 180,
            [scene, detail, new WorkflowStep(WorkflowLibrary.NewId(), "Thank you", 10)]);
        foreach (bool large in new[] { false, true })
        {
            await liveModel.SaveTimerAsync(prior with { Large = large, WarningSeconds = 25 }, lifetime.Token);
            player.Start(flow, live: false);
            timerFace.ApplySize(timerWindow, large);
            RefreshPlayback();
            await Task.Delay(330);
            await SaveElementAsync((FrameworkElement)timerWindow.Content, directory, large ? "timer-large.png" : "timer-compact.png");
            timerFace.VerifyLayout();
        }
        Activate();
        var editor = new TimerSettingsEditor(this);
        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        editor.Dialog.Opened += (_, _) => opening.TrySetResult();
        var closing = ShowModalAsync(editor.Dialog);
        try
        {
            await opening.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(330);
            // Capture the dialog's layout surface, excluding the rest of the desktop.
            FrameworkElement surface = editor.Sections;
            for (var item = (DependencyObject?)editor.Sections; item is not null; item = VisualTreeHelper.GetParent(item))
                if (item is FrameworkElement { Name: "BackgroundElement" } panel) { surface = panel; break; }
            await SaveElementAsync(surface, directory, "timer-settings.png");
        }
        finally
        {
            editor.Dialog.Hide();
            await closing;
            await liveModel.SaveTimerAsync(prior, lifetime.Token);
        }
    }

    private static async Task SaveElementAsync(FrameworkElement element, string directory, string name)
    {
        element.UpdateLayout();
        var rendered = new RenderTargetBitmap();
        await rendered.RenderAsync(element);
        if (rendered.PixelWidth < 16 || rendered.PixelHeight < 16)
            throw new InvalidOperationException("The presenter did not produce a visible layout.");
        var buffer = await rendered.GetPixelsAsync();
        byte[] pixels = new byte[buffer.Length];
        using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
        if (pixels.All(b => b == 0)) throw new InvalidOperationException("Empty presenter render.");
        var folder = await StorageFolder.GetFolderFromPathAsync(directory);
        var file = await folder.CreateFileAsync(name, CreationCollisionOption.FailIfExists);
        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)rendered.PixelWidth, (uint)rendered.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
    }
}
