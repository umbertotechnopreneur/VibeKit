using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private bool cameraSuspended, manualTakeoverPending;

    private async Task ConnectAsync(bool manual = false)
    {
        if (connecting || disconnecting || commandBusy || stopPending || closed) return;
        if (state?.ConnectionAvailable == true) return;
        connecting = true;
        LastConnectionManual = manual;
        connectionIssue = null;
        UpdateEnabled(false);
        try
        {
            await ShowConnectionAttemptAsync(async token =>
            {
                ObsConnectionSettings connection = manual
                    ? ReadManualObsConnection(host.Text.Trim(), ParseObsPort(port.Value), password.Password)
                    : ReadLocalObsConnection();
                connection.Validate();

                await DisconnectAsync();
                client = new ObsClient(connection, reportCleanupFailure: operation => Diagnostics.Record(operation));
                await client.ConnectAsync(token, ConnectionTimeout);
                service = new StudioService(client);
                var result = await service.GetStatusAsync(token);
                token.ThrowIfCancellationRequested();
                if (!result.ConnectionAvailable)
                    throw new ObsConnectionException("The initial OBS status could not be read.");
                confirmedEndpoint = connection.Endpoint.Authority;
                ConnectionWasLost = false;
                SetState(result);
                polling.Start();
                if (manual)
                {
                    settings.Host = connection.Host;
                    settings.Port = connection.Port;
                    settings.ProtectedPassword = LocalSettings.ProtectPassword(connection.Password);
                    SavePreferences();
                }
            }, manual: manual);
        }
        finally
        {
            connecting = false;
            if (!closed)
            {
                UpdateEnabled(service is not null && state?.ConnectionAvailable == true);
            }
        }
    }

    internal static ObsConnectionSettings ReadLocalObsConnection()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "obs-studio", "plugin_config", "obs-websocket", "config.json");
        if (!File.Exists(path))
            throw new InvalidOperationException("Open OBS and enable its WebSocket server, or use Manual connection for portable OBS.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 64 * 1024) throw new InvalidDataException("OBS settings file is too large.");
        using var document = JsonDocument.Parse(stream);
        return ParseLocalObsConnection(document.RootElement);
    }

    internal static ObsConnectionSettings ParseLocalObsConnection(JsonElement config)
    {
        if (config.ValueKind != JsonValueKind.Object) throw new JsonException("Invalid OBS WebSocket settings.");
        if (!config.TryGetProperty("server_enabled", out var enabled) || enabled.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException("In OBS, open Tools → WebSocket Server Settings and enable the server. Then choose Connect.");
        if (!config.TryGetProperty("server_port", out var port) || port.ValueKind != JsonValueKind.Number ||
            !port.TryGetInt32(out int number)) throw new JsonException("Invalid OBS WebSocket port.");
        if (config.TryGetProperty("auth_required", out var auth) && auth.ValueKind == JsonValueKind.False)
            return new(Port: number);
        if (!config.TryGetProperty("server_password", out var secret) || secret.ValueKind != JsonValueKind.String ||
            secret.GetString() is not { Length: > 0 } password)
            throw new InvalidOperationException("OBS requires a WebSocket password. Set it in OBS or use Manual connection.");
        return new(Port: number, Password: password);
    }

    private static int ParseObsPort(double value)
    {
        if (!double.IsFinite(value) || value < 1 || value > 65535 || Math.Truncate(value) != value)
            throw new ArgumentOutOfRangeException(nameof(value), "Use a whole WebSocket port between 1 and 65535.");
        return (int)value;
    }

    private async Task DisconnectAsync()
    {
        bool ownsGate = service is not null;
        if (ownsGate) await obsGate.WaitAsync(lifetime.Token);
        try
        {
            if (stopPending) throw new InvalidOperationException("Wait for the current OBS action before disconnecting.");
            CancelRecordingCue();
            InterruptLivePlayback("OBS disconnected.");
            polling.Stop(); effectsTimer.Stop(); pendingEffects.Clear();
            service = null;
            if (client is not null) await client.DisposeAsync();
            client = null;
            confirmedEndpoint = null;
            if (!closed)
            {
                checkedFlow = null;
                liveModel.Disconnect();
                UpdateEnabled(false);
            }
        }
        finally { if (ownsGate) obsGate.Release(); }
    }

    private async Task PollAsync()
    {
        if (closed || pollBusy || connecting || disconnecting || stopPending || service is null || !await obsGate.WaitAsync(0, lifetime.Token)) return;
        pollBusy = true;
        try { SetState(await service.GetStatusAsync(lifetime.Token)); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { Offline(error); }
        finally { pollBusy = false; obsGate.Release(); }
    }

    private async Task CommandAsync(string operation, Func<CancellationToken, Task<StudioStatus>> action, bool takeover = false)
    {
        if (closed || disconnecting || service is null || stopPending || manualTakeoverPending) return;
        if (operation is "scene" or "record.pause") CancelRecordingCue();
        // A deliberate scene or pause command can follow an already-sent automation
        // request. The command is submitted only once, after rechecking Stop.
        if (takeover) { manualTakeoverPending = true; UpdateEnabled(true); }
        bool acquired;
        try { acquired = await obsGate.WaitAsync(takeover ? 12000 : 0, lifetime.Token); }
        catch (OperationCanceledException) when (closed) { return; }
        finally { if (takeover) manualTakeoverPending = false; }
        if (!acquired)
        {
            notice.Text = "An OBS request is finishing. Try again in a moment.";
            UpdateEnabled(state?.ConnectionAvailable == true);
            return;
        }
        if (closed || stopPending || service is null || state?.ConnectionAvailable != true)
        {
            obsGate.Release();
            if (!closed) UpdateEnabled(state?.ConnectionAvailable == true);
            return;
        }
        commandBusy = true;
        // A deliberate command wins over an older, not-yet-sent slider gesture.
        pendingEffects.Clear(); effectsTimer.Stop();
        UpdateEnabled(state?.ConnectionAvailable == true);
        try
        {
            SetState(await action(lifetime.Token));
            if (!closed && state?.ActionWarnings.Count == 0) notice.Text = state?.OutputPath is { Length: > 0 } saved ? "Video saved: " + saved : "";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (ObsConnectionException error) { Offline(error); }
        catch (Exception error) { Fail(operation, error); }
        finally
        {
            commandBusy = false; obsGate.Release();
            if (!closed) UpdateEnabled(service is not null && state?.ConnectionAvailable == true);
        }
    }

    private async Task StopRecordingAsync()
    {
        if (state?.IsRecording == true) CancelRecordingCue();
        else if (CancelRecordingCue()) return;
        if (closed || service is null || !liveModel.TryRequestStop()) return;
        Diagnostics.Record("record.stop.requested");
        InterruptLivePlayback("Recording stop requested.");
        pendingEffects.Clear(); effectsTimer.Stop();
        stop.Content = "Stop requested…";
        UpdateEnabled(true);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        bool acquired = false;
        try
        {
            // One explicit Stop may wait for the bounded request already in flight.
            // Polls and unsent slider gestures cannot get ahead of it.
            await obsGate.WaitAsync(deadline.Token);
            acquired = true;
            if (service is null || state?.ConnectionAvailable != true)
                throw new ObsConnectionException("Stop was not sent because OBS disconnected. Check OBS before reconnecting.");
            var pending = liveModel.ExecuteRequestedStopAsync(service, deadline.Token);
            RefreshStopReceipt();
            var result = await pending;
            SetState(result);
            if (!closed && result.RetakeFile is { Length: > 0 } retakes)
                ShowRetakeReceipt(localization.Text("Retake markers") + " · " + retakes);
            if (!closed && liveModel.Snapshot.StopPhase == StopPhase.Confirmed)
                SetLastSubtitleRecording(result.OutputPath);
            if (result.StopReplyMilliseconds is double elapsed)
                Diagnostics.Record("record.stop.acknowledged", elapsedMs: elapsed);
        }
        catch (ObsConnectionException error)
        {
            Offline(error);
        }
        catch (OperationCanceledException)
        {
            if (!closed && !lifetime.IsCancellationRequested) Fail("record.stop", new TimeoutException("Stop was not sent."));
        }
        catch (Exception error)
        {
            Fail("record.stop", error);
        }
        finally
        {
            // A timeout while waiting for an older action can occur before the common Stop executor runs.
            if (liveModel.Snapshot.StopPhase == StopPhase.Requested) liveModel.FailStop(false);
            if (acquired) obsGate.Release();
            if (!closed) { stop.Content = "■ Stop and save"; UpdateEnabled(service is not null && state?.ConnectionAvailable == true); }
        }
    }

    private Task ToggleAudioAsync(string input)
    {
        if (service is not { } connected || !AvailableCommands.CanMute(input) ||
            state is not { } observed || !observed.AudioMutes.TryGetValue(input, out bool muted))
            return Task.CompletedTask;
        return CommandAsync("audio.mute", token => connected.SetAudioMutedAsync(input, !muted, token));
    }

    private void QueueEffect(string key, Func<CancellationToken, Task> action)
    {
        if (closed || syncing || stopPending || service is null || state?.ConnectionAvailable != true) return;
        pendingEffects[key] = action;
        effectsTimer.Start();
    }

    private async Task FlushEffectsAsync()
    {
        if (closed || stopPending || service is null || state?.ConnectionAvailable != true) { effectsTimer.Stop(); pendingEffects.Clear(); return; }
        if (pendingEffects.Count == 0) { effectsTimer.Stop(); return; }
        if (!await obsGate.WaitAsync(0, lifetime.Token)) return;
        // At most one request chain per tick; values overwrite their keyed slot.
        var (key, action) = pendingEffects.First();
        pendingEffects.Remove(key);
        try { await action(lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (ObsConnectionException error) { Offline(error); }
        catch (Exception error) { Fail("effect", error); }
        finally { obsGate.Release(); }
    }

    private void SetState(StudioStatus result)
    {
        if (closed) return;
        if (result.IsRecording != (state?.IsRecording ?? false)) deckRun++;
        if (result is { ConnectionAvailable: true, IsFresh: true }) transportErrorType = null;
        if (result.SceneName != state?.SceneName) pendingEffects.Remove("screen");
        if (recordingCue is { } cue && (!result.ConnectionAvailable || !result.IsFresh || result.IsRecording || result.IsPaused || result.SceneName != cue.Scene))
            CancelRecordingCue();
        ObserveWorkflowStatus(result);
        if (!result.ConnectionAvailable && state?.ConnectionAvailable == true)
        {
            ConnectionWasLost = true;
            if (LastConnectionManual) manualConnection.IsExpanded = true;
        }
        liveModel.Observe(result);
        if (result is { IsFresh: true, ConnectionAvailable: true }) deckObsConfirmedAt = DateTime.UtcNow;
        if (!result.ConnectionAvailable)
        {
            polling.Stop(); effectsTimer.Stop(); pendingEffects.Clear();
        }
        pause.Content = PauseLabel(result.IsPaused);
        PauseHelp(pause, result.IsPaused, false);
        notice.Text = string.Join(" · ", result.ActionWarnings);
        syncing = true;
        try
        {
            if (!pendingEffects.ContainsKey("blur")) blur.IsOn = result.BlurEnabled;
            if (!pendingEffects.ContainsKey("blur-intensity")) blurIntensity.Value = result.BlurIntensity;
            if (result.Screen is { } screen && !pendingEffects.ContainsKey("screen"))
            { screenZoom.Value = screen.Zoom; screenX.Value = screen.X; screenY.Value = screen.Y; }
            foreach (var (key, controls) in vignettes)
                if (result.Vignettes.TryGetValue(key, out var vignette) && !pendingEffects.ContainsKey("vignette-" + key))
                { controls.Toggle.IsOn = vignette.Enabled; controls.Slider.Value = vignette.Strength; }
        }
        finally { syncing = false; }
        foreach (var (name, button) in audioButtons)
            button.Content = (name == "Mic/Aux" ? "Microphone" : "Desktop audio") + " · "
                + (result.AudioMutes.TryGetValue(name, out bool muted) ? muted ? "MUTED" : "ON" : "unavailable");
        ApplyTheme();
        UpdateEnabled(result.ConnectionAvailable);
        if (player.Mode == WorkflowMode.Live && player.State == WorkflowState.Finished) RefreshPlayback();
    }

    private void UpdateEnabled(bool connected)
    {
        var commands = AvailableCommands;
        retakeButton.IsEnabled = CanMarkRetake;
        bool ready = connected && commands.CanCommand;
        RefreshConnectionPanel();
        foreach (var (name, button) in sceneButtons)
            button.IsEnabled = name == "Privacy" ? connected && commands.CanTakeOver : ready;
        bool countdownPending = recordingCue?.IsPending == true;
        record.IsEnabled = recordingCue is null && connected && commands.CanStart;
        if (!stopPending) stop.Content = countdownPending ? "Cancel recording countdown" : "■ Stop and save";
        ActionHelp(stop, countdownPending ? "Cancel recording countdown" : "■ Stop and save");
        stop.IsEnabled = countdownPending || (connected && commands.CanStop);
        pause.IsEnabled = connected && commands.CanPause && !takeCommandPending && (!LiveCheckActive || CanToggleTakePause);
        foreach (var (name, button) in audioButtons)
            button.IsEnabled = connected && commands.CanMute(name);
        blur.IsEnabled = blurIntensity.IsEnabled = ready && state?.BlurAvailable == true;
        screenZoom.IsEnabled = ready && state?.Screen is not null;
        screenX.IsEnabled = screenY.IsEnabled = screenZoom.IsEnabled && screenZoom.Value > 1;
        refreshScreenPresets?.Invoke();
        foreach (var (key, controls) in vignettes)
            controls.Toggle.IsEnabled = controls.Slider.IsEnabled = ready && state?.Vignettes.ContainsKey(key) == true;
        RenderTransportStatus();
        UpdateWorkflowControls();
        RefreshDeskReadings();
        RefreshStopReceipt();
    }

    private void Offline(Exception error)
    {
        Diagnostics.Record("obs.connection", error);
        if (closed) return;
        transportErrorType = error.GetBaseException().GetType().Name;
        CancelRecordingCue();
        InterruptLivePlayback("OBS connection lost.");
        polling.Stop(); effectsTimer.Stop(); pendingEffects.Clear();
        checkedFlow = null;
        if (state?.ConnectionAvailable == true)
        {
            ConnectionWasLost = true;
            if (LastConnectionManual) manualConnection.IsExpanded = true;
        }
        liveModel.Disconnect();
        notice.Text = "";
        foreach (var (name, button) in audioButtons) button.Content = name + " · offline";
        UpdateEnabled(false);
    }

    private async Task RefreshCamerasAsync()
    {
        if (cameraBusy || cameraSuspended) return;
        await RunCameraAsync(async token =>
        {
            var devices = await camera.Value.ListAsync(token);
            if (closed || cameraSuspended) return;
            cameras.ItemsSource = devices;
            cameras.SelectedItem = devices.FirstOrDefault(device => device.Id == settings.CameraId) ?? devices.FirstOrDefault();
            cameraNotice.Text = devices.Count == 0 ? "No camera found." : "Choose a camera, then Open controls. OBS selects its video source separately.";
        });
    }

    private async Task OpenCameraAsync()
    {
        if (cameraBusy || cameraSuspended) return;
        if (cameras.SelectedItem is not CameraDevice device) { await RefreshCamerasAsync(); return; }
        pendingCamera.Clear(); cameraTimer.Stop();
        await RunCameraAsync(async token =>
        {
            var values = await camera.Value.OpenAsync(device.Id, token);
            if (closed || cameraSuspended) return;
            settings.CameraId = device.Id; SavePreferences(); SetCameraState(values);
        });
    }

    private async Task CameraFrameAsync(CameraFraming? frame)
    {
        if (cameraBusy || cameraSuspended) return;
        pendingCamera.Clear(); cameraTimer.Stop();
        await RunCameraAsync(async token => SetCameraState(await camera.Value.FrameAsync(frame, token)));
    }

    private async Task FlushCameraAsync()
    {
        if (closed || cameraSuspended || pendingCamera.Count == 0) { cameraTimer.Stop(); return; }
        if (cameraBusy) return;
        var (property, value) = pendingCamera.First();
        pendingCamera.Remove(property);
        await RunCameraAsync(async token => SetCameraState(await camera.Value.SetAsync(property, value, token)));
    }

    private async Task RunCameraAsync(Func<CancellationToken, Task> operation)
    {
        cameraBusy = true;
        refreshCameraPresets?.Invoke();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        try
        {
            Task task = operation(request.Token);
            await task.WaitAsync(TimeSpan.FromSeconds(5), lifetime.Token);
        }
        catch (TimeoutException error)
        {
            request.Cancel();
            cameraSuspended = true;
            pendingCamera.Clear(); cameraTimer.Stop();
            foreach (var slider in cameraSliders.Values) slider.IsEnabled = false;
            cameraNotice.Text = "Camera driver timed out. Controls are paused; reconnect the camera and reopen this panel. OBS controls remain available.";
            Diagnostics.Record("camera.timeout", error);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            pendingCamera.Clear(); cameraTimer.Stop();
            cameraNotice.Text = "Camera controls unavailable: " + error.Message;
            Diagnostics.Record("camera.controls", error);
        }
        finally { cameraBusy = false; refreshCameraPresets?.Invoke(); }
    }

    private void SetCameraState(IReadOnlyDictionary<CameraProperty, CameraValue> values)
    {
        if (closed || cameraSuspended) return;
        cameraValues = values;
        syncing = true;
        try
        {
            foreach (var (property, slider) in cameraSliders)
            {
                bool available = values.TryGetValue(property, out var value) && value.Manual;
                slider.IsEnabled = available;
                if (!available) continue;
                slider.Minimum = value!.Minimum; slider.Maximum = value.Maximum; slider.StepFrequency = value.Step;
                if (!pendingCamera.ContainsKey(property)) slider.Value = value.Value;
            }
        }
        finally { syncing = false; }
        cameraNotice.Text = values.Count == 0 ? "This camera does not expose native pan, tilt or zoom." : "Native camera controls ready. Unsupported adjustments are disabled.";
    }

    private void Shutdown()
    {
        if (closed) return;
        closed = true; CancelRecordingCue(); lifetime.Cancel();
        deckClock.Stop();
        ClearDeckState();
        CloseWorkflow();
        polling.Stop(); effectsTimer.Stop(); cameraTimer.Stop(); smokeTimer?.Stop();
        pendingEffects.Clear(); pendingCamera.Clear();
        systemSettings.ColorValuesChanged -= SystemThemeChanged;
        localization.Dispose();
        if (camera.IsValueCreated) camera.Value.Dispose();
        if (client is not null) _ = CloseClientAsync(client);
    }

    private static async Task CloseClientAsync(ObsClient connection)
    {
        try { await connection.DisposeAsync(); }
        catch (Exception error) { Diagnostics.Record("obs.close", error); }
    }
}
