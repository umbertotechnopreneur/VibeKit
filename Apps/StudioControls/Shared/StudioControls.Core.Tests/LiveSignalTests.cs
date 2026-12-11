using System.Text.Json;
using VibeKit.StudioControls.Core;

internal static class LiveSignalTests
{
    private sealed class Clock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public void Advance(double seconds) => ticks += TimeSpan.FromSeconds(seconds).Ticks;
    }

    private static JsonElement Packet(string name, double left, double right) => JsonSerializer.SerializeToElement(new
    {
        op = 5, d = new { eventType = "InputVolumeMeters", eventData = new { inputs = new[] {
            new { inputName = name, inputLevelsMul = new[] { new[] { 0.0, left, 1.1 }, new[] { 0.0, right, 1.5 } } }
        } } }
    });

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Live signal mismatch.");
    }

    public static Task Levels()
    {
        var clock = new Clock();
        var meter = new MicrophoneReading(clock);
        meter.Observe(Packet("Desktop Audio", 1, 1));
        Check(meter.Status == "unknown");
        var quiet = Packet("Mic/Aux", 0, 0.005);
        meter.Observe(quiet);
        for (int i = 1; i <= 5; ++i) { clock.Advance(0.5); meter.Observe(quiet); }
        Check(meter.Status == "ok");
        clock.Advance(0.5);
        meter.Observe(quiet);
        Check(meter.Status == "low");
        meter.Observe(Packet("Mic/Aux", 0.01, 1.0));
        Check(meter.Status == "clip");
        for (int i = 0; i < 3; ++i) { clock.Advance(0.5); meter.Observe(Packet("Mic/Aux", .2, .3)); }
        Check(meter.Status == "clip");
        clock.Advance(.5);
        meter.Observe(Packet("Mic/Aux", .2, .3));
        Check(meter.Status == "ok");
        clock.Advance(1);
        Check(meter.Status == "unknown");
        meter.Observe(quiet);
        Check(meter.Status == "ok");
        meter.Observe(Packet("Other microphone", .1, .1));
        Check(meter.Status == "unknown");
        return Task.CompletedTask;
    }

    public static async Task Routing()
    {
        var fake = new FakeObs { Recording = true, Handle = (command, _) => command == "GetSpecialInputs"
            ? JsonSerializer.SerializeToElement(new { mic1 = "Studio microphone", desktop1 = "Speakers" }) : null };
        var service = new StudioService(fake);
        var state = await service.GetStatusAsync();
        Check(state.AudioAvailable["Mic/Aux"]);
        Check(fake.Requests.Any(r => r.Type == "GetInputMute" && r.Data.GetProperty("inputName").GetString() == "Studio microphone"));
        await service.SetAudioMutedAsync("Mic/Aux", true);
        Check(fake.Requests.Single(r => r.Type == "SetInputMute").Data.GetProperty("inputName").GetString() == "Studio microphone");
        var reading = new MicrophoneReading(new Clock());
        reading.Observe(Packet("Mic/Aux", 1, 1), "Studio microphone");
        Check(reading.Status == "unknown");
        reading.Observe(Packet("Studio microphone", .1, 1), "Studio microphone");
        Check(reading.Status == "clip");
    }

    public static async Task Subscription()
    {
        var identified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var socket = new FakeTransport { Authentication = true, Identified = () => identified.TrySetResult() };
        var meter = new MicrophoneMeter(new ObsConnectionSettings("127.0.0.1", 4455, "test-password"), () => socket);
        meter.SetActive(true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await identified.Task.WaitAsync(timeout.Token);
        socket.Push(Packet("Mic/Aux", .5, .2).GetRawText());
        while (meter.Status == "unknown") await Task.Delay(10, timeout.Token);
        Check(meter.Status == "ok");
        meter.SetActive(false);
        socket.Push(Packet("Mic/Aux", 1, 1).GetRawText());
        await meter.DisposeAsync();
        var sent = socket.Sent.Single();
        Check(sent.GetProperty("op").GetInt32() == 1 && sent.GetProperty("d").GetProperty("eventSubscriptions").GetInt32() == 65536);
        Check(socket.Disposals == 1 && meter.Status == "unknown");
    }

    public static Task Forecast()
    {
        var flow = new Workflow(WorkflowLibrary.NewId(), "Demo", 300,
            [new(WorkflowLibrary.NewId(), "Intro", 100), new(WorkflowLibrary.NewId(), "Detail", 200)]);
        var clock = new Clock();
        var player = new WorkflowPlayer(clock);
        Check(player.FiveMinuteOffsetSeconds is null);
        player.Start(flow, false);
        clock.Advance(12.25);
        Check(player.FiveMinuteOffsetSeconds == 0);
        player.ExtendCurrent(10);
        player.ExtendCurrent(20);
        Check(player.FiveMinuteOffsetSeconds == 30);
        player.Pause();
        clock.Advance(55);
        Check(player.FiveMinuteOffsetSeconds == 30);
        player.Resume();
        clock.Advance(7.75);
        player.Next();
        Check(player.FiveMinuteOffsetSeconds == -80);
        player.StartFree(30);
        Check(player.FiveMinuteOffsetSeconds is null);

        var model = new StudioLiveModel();
        model.Player.Start(flow, true);
        model.Observe(new StudioStatus { IsRecording = true, IsPaused = true, Timecode = "00:00:23.000" });
        Check(model.Snapshot.FiveMinuteOffsetSeconds == 23);
        model.Player.Confirm(model.Player.Ticket);
        model.Player.Pause();
        Check(model.Snapshot.FiveMinuteOffsetSeconds == 23);
        model.Observe(new StudioStatus { IsRecording = true, IsFresh = false });
        Check(model.Snapshot.FiveMinuteOffsetSeconds is null);
        return Task.CompletedTask;
    }
}
