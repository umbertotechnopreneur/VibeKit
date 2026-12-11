using System.Text.Json;
using VibeKit.StudioControls.Core;

internal static class RetakeTests
{
    private sealed class Source(string folder) : IObsClient
    {
        public long ConnectionGeneration => 1;
        public long RecordingEpoch { get; set; } = 1;
        public string? RecordingStartPath { get; set; } = Path.Combine(folder, "demo.mkv");
        public long SplitEpoch { get; set; }
        public bool Paused { get; set; }
        public long Milliseconds { get; set; } = 134567;
        public Task<JsonElement> CallAsync(string requestType, object? data = null, CancellationToken cancellationToken = default)
        {
            object reply = requestType switch
            {
                "GetRecordStatus" => new { outputActive = true, outputPaused = Paused, outputDuration = Milliseconds },
                "GetRecordDirectory" => new { recordDirectory = folder },
                "StopRecord" => new { outputPath = Path.Combine(folder, "demo.mkv") },
                _ => throw new InvalidOperationException(requestType)
            };
            return Task.FromResult(JsonSerializer.SerializeToElement(reply));
        }
    }

    internal static async Task MediaTimeAndOwnership()
    {
        var directory = Directory.CreateTempSubdirectory("studio-retakes-");
        try
        {
            var client = new Source(directory.FullName);
            var studio = new StudioService(client);
            var first = await studio.MarkRetakeAsync();
            if (first.Timecode != "00:02:14.567" || !File.Exists(first.Path)) throw new Exception("Marker must be durable before Stop.");
            client.Paused = true;
            try { await studio.MarkRetakeAsync(); throw new Exception("Accepted a paused recording."); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("timecode")) { }
            client.Paused = false;
            client.Milliseconds += 2450;
            var second = await studio.MarkRetakeAsync();
            var receipt = await studio.SetRecordingAsync(false);
            if (second.Count != 2 || receipt.RetakeFile != receipt.OutputPath + ".retakes.tsv" ||
                !File.ReadAllLines(receipt.RetakeFile).SequenceEqual(["Marker\tRecording time", "1\t00:02:14.567", "2\t00:02:17.017"]))
                throw new Exception("Output timeline or sidecar association changed.");
            var interrupted = await studio.MarkRetakeAsync();
            client.RecordingEpoch++;
            var fresh = await studio.MarkRetakeAsync();
            client.SplitEpoch++;
            var split = await studio.SetRecordingAsync(false);
            if (fresh.Count != 1 || fresh.Path == interrupted.Path || split.RetakeFile != fresh.Path ||
                !File.Exists(interrupted.Path) || !File.Exists(fresh.Path))
                throw new Exception("Markers from an external stop or a file split were lost or misattributed.");
            var collide = await studio.MarkRetakeAsync();
            client.RecordingEpoch++;
            client.SplitEpoch = 0;
            var another = await studio.MarkRetakeAsync();
            if ((await studio.SetRecordingAsync(false)).RetakeFile != another.Path || !File.Exists(collide.Path))
                throw new Exception("Publishing replaced an existing marker file.");
            File.Delete(receipt.RetakeFile!);
            client.RecordingStartPath = null;
            var attached = await studio.MarkRetakeAsync();
            if ((await studio.SetRecordingAsync(false)).RetakeFile != attached.Path)
                throw new Exception("A late connection cannot identify earlier recording segments.");
        }
        finally { directory.Delete(true); }
    }
}
