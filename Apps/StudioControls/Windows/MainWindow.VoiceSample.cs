using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using global::Windows.Devices.Enumeration;
using global::Windows.Media.Capture;
using global::Windows.Media.MediaProperties;
using global::Windows.Storage;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private const double MaxVoiceSampleSeconds = 30;
    private const double MinVoiceSampleSeconds = 3;
    private static string RecordedVoiceSamplesDirectory => Path.Combine(Path.GetTempPath(), "StudioControls", "VoiceCalibration");
    private static string VoiceCalibrationPath => Path.Combine(RecordedVoiceSamplesDirectory, "reference.json");
    private const string VoiceSampleHelp =
        "Aim for 10–20 seconds of clean speech. Use at least 3 seconds. The voice model uses up to 30 seconds.";

    private async Task RecordDubVoiceSampleAsync()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var temporary = Directory.CreateTempSubdirectory("studio-voice-sample-");
        string samplePath = Path.Combine(temporary.FullName, "sample.wav");
        var input = new ComboBox { MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetAutomationId(input, "DubVoiceMicrophone");
        var record = new Button { Content = localization.Text("Start sample recording"), IsEnabled = false };
        var stop = new Button { Content = localization.Text("Stop sample recording"), IsEnabled = false };
        var progress = new ProgressBar { Maximum = MaxVoiceSampleSeconds };
        var counter = Text("");
        var status = Text(localization.Text("Looking for microphones…"));
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var commands = new ActionStrip();
        commands.Children.Add(record);
        commands.Children.Add(stop);
        var body = Column();
        body.Children.Add(Text(localization.Text(VoiceSampleHelp)));
        body.Children.Add(Field(input, localization.Text("Microphone"), localization.Text("Choose the microphone for your voice sample.")));
        body.Children.Add(commands);
        body.Children.Add(counter);
        body.Children.Add(progress);
        body.Children.Add(status);
        var dialog = Dialog("Record a voice sample", body, "Use sample");
        dialog.IsPrimaryButtonEnabled = false;
        Task? captureTask = null;
        TaskCompletionSource<bool>? finish = null;
        bool ready = false;

        void UpdateCounter(double elapsed)
        {
            progress.Value = Math.Min(elapsed, MaxVoiceSampleSeconds);
            string display = string.Format(localization.Text("{0:0.0} / {1:0} seconds"), progress.Value, MaxVoiceSampleSeconds);
            if (counter.Text != display) counter.Text = display;
        }

        UpdateCounter(0);
        dialog.Opened += async (_, _) =>
        {
            try
            {
                var microphones = await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture);
                if (cancellation.IsCancellationRequested || closed) return;
                string defaultId = global::Windows.Media.Devices.MediaDevice.GetDefaultAudioCaptureId(
                    global::Windows.Media.Devices.AudioDeviceRole.Default);
                foreach (var microphone in microphones.Where(device => device.IsEnabled))
                    input.Items.Add(new ComboBoxItem { Content = microphone.Name, Tag = microphone.Id });
                input.SelectedItem = input.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, defaultId))
                    ?? input.Items.OfType<ComboBoxItem>().FirstOrDefault();
                status.Text = localization.Text(input.SelectedItem is null ? "No microphone is available." : "Ready to record your voice.");
                record.IsEnabled = input.SelectedItem is not null;
            }
            catch (Exception error)
            {
                Diagnostics.Record("dub.microphone.list", error);
                if (!cancellation.IsCancellationRequested && !closed)
                    status.Text = localization.Text("Could not list microphones.");
            }
        };

        record.Click += async (_, _) =>
        {
            if (input.SelectedItem is not ComboBoxItem { Tag: string id } || captureTask is { IsCompleted: false }) return;
            captureTask = CaptureAsync(id);
            await captureTask;
        };
        stop.Click += (_, _) => finish?.TrySetResult(true);
        dialog.Closing += (_, args) =>
        {
            if (args.Result != ContentDialogResult.Primary) cancellation.Cancel();
        };
        try
        {
            ContentDialogResult result = await ShowModalAsync(dialog);
            cancellation.Cancel();
            if (captureTask is not null) await captureTask;
            if (result != ContentDialogResult.Primary || !ready || closed) return;
            string saved = RecordedVoiceSamplesDirectory;
            Directory.CreateDirectory(saved);
            string destination = Path.Combine(saved, "voice-" + Guid.NewGuid().ToString("N") + ".wav");
            File.Move(samplePath, destination);
            dubSample.Text = destination;
        }
        catch (Exception error)
        {
            Diagnostics.Record("dub.microphone.save", error);
            if (!closed) subtitleStatus.Text = "Could not save the voice sample.";
        }
        finally
        {
            try { temporary.Delete(recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Diagnostics.Record("dub.microphone.cleanup", error); }
        }

        async Task CaptureAsync(string microphone)
        {
            ready = false;
            dialog.IsPrimaryButtonEnabled = input.IsEnabled = record.IsEnabled = false;
            var recordingFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            finish = recordingFinished;
            stop.IsEnabled = false;
            UpdateCounter(0);
            status.Text = localization.Text("Opening the microphone…");
            try
            {
                var folder = await StorageFolder.GetFolderFromPathAsync(temporary.FullName);
                var file = await folder.CreateFileAsync("sample.wav", CreationCollisionOption.ReplaceExisting);
                double seconds = await CaptureVoiceSampleAsync(microphone, file, recordingFinished, UpdateCounter, () =>
                {
                    if (cancellation.IsCancellationRequested) return;
                    stop.IsEnabled = true;
                    status.Text = localization.Text("Recording your voice…");
                }, cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if (seconds < MinVoiceSampleSeconds)
                {
                    status.Text = localization.Text("The recording is too short. Record at least 3 seconds.");
                    return;
                }
                ready = true;
                dialog.IsPrimaryButtonEnabled = true;
                status.Text = localization.Text("Sample ready. Use it or record again.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error)
            {
                Diagnostics.Record("dub.microphone.capture", error);
                if (!cancellation.IsCancellationRequested && !closed)
                    status.Text = localization.Text("Could not record. Check the microphone and Windows microphone permissions.");
            }
            finally
            {
                stop.IsEnabled = false;
                if (!cancellation.IsCancellationRequested && !closed)
                    input.IsEnabled = record.IsEnabled = true;
                finish = null;
            }
        }
    }

    private async Task<double> CaptureVoiceSampleAsync(string microphone, StorageFile file, TaskCompletionSource<bool> finish,
        Action<double> update, Action started, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var capture = new MediaCapture();
        capture.Failed += (_, _) => finish.TrySetResult(false);
        await capture.InitializeAsync(new MediaCaptureInitializationSettings
        {
            AudioDeviceId = microphone, StreamingCaptureMode = StreamingCaptureMode.Audio
        });
        token.ThrowIfCancellationRequested();
        await capture.StartRecordToStorageFileAsync(MediaEncodingProfile.CreateWav(AudioEncodingQuality.Medium), file);
        var clock = Stopwatch.StartNew();
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(100);
        timer.Tick += (_, _) => update(clock.Elapsed.TotalSeconds);
        bool valid = false;
        try
        {
            started();
            timer.Start();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task limit = Task.Delay(TimeSpan.FromSeconds(MaxVoiceSampleSeconds), deadline.Token);
            Task ended = await Task.WhenAny(finish.Task, limit).WaitAsync(token);
            deadline.Cancel();
            token.ThrowIfCancellationRequested();
            valid = ended == limit || await finish.Task;
        }
        finally
        {
            clock.Stop();
            timer.Stop();
            await capture.StopRecordAsync();
        }
        if (!valid) throw new IOException("Audio capture stopped unexpectedly.");
        update(clock.Elapsed.TotalSeconds);
        return clock.Elapsed.TotalSeconds;
    }
}
