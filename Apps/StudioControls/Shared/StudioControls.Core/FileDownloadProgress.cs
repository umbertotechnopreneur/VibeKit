using System.Diagnostics;
using System.Globalization;

namespace VibeKit.StudioControls.Core;

public sealed record FileDownloadProgress(string Name, long ReceivedBytes, long? TotalBytes)
{
    public double? Percent => TotalBytes is > 0
        ? Math.Clamp(100d * ReceivedBytes / TotalBytes.Value, 0, 100)
        : TotalBytes == 0 ? 100 : null;

    public static string FormatBytes(long bytes, CultureInfo culture)
    {
        foreach (var (unit, scale) in new[] { ("GiB", 1L << 30), ("MiB", 1L << 20), ("KiB", 1L << 10) })
            if (bytes >= scale) return (bytes / (double)scale).ToString("0.##", culture) + " " + unit;
        return bytes.ToString(culture) + " B";
    }
}

/// <summary>Rate-limits byte updates while always reporting the start and completion of a transfer.</summary>
public sealed class DownloadProgressReporter(string name, IProgress<FileDownloadProgress>? progress)
{
    private long lastReported;
    private long lastBytes = -1;
    private long? lastTotal;

    public void Update(long received, long? total, bool complete = false)
    {
        if (progress is null || (lastBytes == received && lastTotal == total)) return;
        if (!complete && lastBytes >= 0 && Stopwatch.GetElapsedTime(lastReported) < TimeSpan.FromMilliseconds(350)) return;
        lastReported = Stopwatch.GetTimestamp();
        lastBytes = received;
        lastTotal = total;
        progress.Report(new(name, received, total));
    }

    public async Task CopyAsync(Stream source, Stream destination, long? total, CancellationToken token)
    {
        byte[] buffer = new byte[128 * 1024];
        long received = 0;
        Update(received, total);
        int count;
        while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            received += count;
            Update(received, total);
        }
        Update(received, total, complete: true);
    }
}
