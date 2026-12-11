using System.Globalization;
using System.Text;
using System.Text.Json;

namespace VibeKit.StudioControls.Core;

public sealed record RetakeMarker(int Count, string Timecode, string Path);

public sealed partial class StudioService
{
    private RetakeMarker? lastRetake;
    private (long Connection, long Take) markerTake;
    private (long Connection, long Take) TakeIdentity => (client.ConnectionGeneration, client.RecordingEpoch);
    private long segmentAtFirstMarker, previousMarkerMs;
    private bool markedAcrossSegments;
    public int RetakeCount => markerTake == TakeIdentity ? lastRetake?.Count ?? 0 : 0;

    public Task<RetakeMarker> MarkRetakeAsync(CancellationToken cancellationToken = default) => RunAsync(async token =>
    {
        // Read the recording clock when the operator presses the key. This clock excludes paused footage.
        JsonElement record = await CallAsync("GetRecordStatus", null, token).ConfigureAwait(false);
        if (!JsonRead.Boolean(record, "outputActive") || JsonRead.Boolean(record, "outputPaused") ||
            !record.TryGetProperty("outputDuration", out var duration) || !duration.TryGetInt64(out long milliseconds) || milliseconds < 0)
            throw new InvalidOperationException("A running recording with an OBS timecode is required.");
        var take = TakeIdentity;
        var segment = client.SplitEpoch;
        bool first = lastRetake is null || take != markerTake || milliseconds < previousMarkerMs;
        string path;
        if (first)
        {
            var reply = await CallAsync("GetRecordDirectory", null, token).ConfigureAwait(false);
            string directory = JsonRead.String(reply, "recordDirectory");
            if (TakeIdentity != take || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
                throw new InvalidOperationException("The OBS recording folder is unavailable.");
            path = Path.Combine(directory, $"Retakes-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.tsv");
        }
        else path = lastRetake!.Path;

        string time = FormattableString.Invariant($"{milliseconds / 3600000:00}:{milliseconds / 60000 % 60:00}:{milliseconds / 1000 % 60:00}.{milliseconds % 1000:000}");
        int count = first ? 1 : lastRetake!.Count + 1;
        // A marker survives an external OBS Stop, an app exit and a dropped connection.
        byte[] bytes = Encoding.UTF8.GetBytes((first ? "Marker\tRecording time\n" : "")
            + count.ToString(CultureInfo.InvariantCulture) + "\t" + time + "\n");
        using (var stream = new FileStream(path, first ? FileMode.CreateNew : FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            long length = stream.Seek(0, SeekOrigin.End);
            try { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            catch (IOException) { stream.SetLength(length); throw; }
        }
        if (first) { segmentAtFirstMarker = segment; markedAcrossSegments = segment > 0; }
        markedAcrossSegments |= client.SplitEpoch != segmentAtFirstMarker;
        markerTake = take;
        previousMarkerMs = milliseconds;
        return lastRetake = new(count, time, path);
    }, cancellationToken);

    private string? FinishRetakes(string recording)
    {
        var marker = lastRetake;
        lastRetake = null;
        if (marker is null || markerTake != TakeIdentity) return null;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!Path.IsPathFullyQualified(recording) || !string.Equals(recording, client.RecordingStartPath, comparison) ||
            markedAcrossSegments || client.SplitEpoch != segmentAtFirstMarker)
            return marker.Path;
        string destination = recording + ".retakes.tsv";
        try { File.Move(marker.Path, destination); return destination; }
        catch (IOException) { return marker.Path; }
        catch (UnauthorizedAccessException) { return marker.Path; }
    }
}
