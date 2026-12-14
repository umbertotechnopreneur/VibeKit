using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenAIUsage;

/// <summary>Fallback for closed calendar days whose original local session logs have disappeared.</summary>
internal static class LocalTokenDayArchive
{
    private const int MaximumBytes = 16 * 1024;
    private sealed record Entry(DateOnly Day, long Total, long Cached, long Output);

    internal static bool Merge(string directory, string profile, TimeZoneInfo zone, LocalTokenDay[] days,
        bool partial, CancellationToken cancellation)
    {
        if (days.Length < 2) return true;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            // Segregate profiles and calendar boundaries without writing paths or identities.
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile + "\0" + zone.Id)))[..24];
            string path = Path.Combine(directory, $"local-tokens-{key}.days.json");
            var today = days[^1].Day;
            var oldest = today.AddDays(-29);
            using var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var saved = Read(path);
            var records = saved.Where(e => e.Day >= oldest && e.Day < today).ToDictionary(e => e.Day);
            bool changed = records.Count != saved.Length;
            long available = long.MaxValue - days.Sum(d => d.Tokens?.Total ?? 0);
            for (int i = 0; i < days.Length - 1; i++)
            {
                var day = days[i];
                records.TryGetValue(day.Day, out var prior);
                if (day.Tokens is { } live)
                {
                    // Never add a saved total to a live reading. Partial removal of old log
                    // files must not silently shrink a more complete fallback.
                    if (prior is null || live.Total > prior.Total)
                    {
                        records[day.Day] = new(day.Day, live.Total, live.Cached, live.Output);
                        changed = true;
                    }
                }
                else if (prior is not null)
                {
                    if (prior.Total > available) throw new InvalidDataException();
                    available -= prior.Total;
                    days[i] = new(day.Day, new TokenInterval(prior.Total, prior.Cached, prior.Output)) { FromArchive = true };
                }
            }

            // Ignore a backwards clock jump rather than destroying later observations.
            if (!partial && changed && !saved.Any(e => e.Day >= today))
                Write(path, records.Values.OrderBy(e => e.Day).ToArray(), cancellation);
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
            JsonException or ArgumentException or NotSupportedException or OverflowException)
        {
            // A missing, locked or malformed archive must never hide the current readings.
            return false;
        }
    }

    private static Entry[] Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is < 1 or > MaximumBytes) throw new InvalidDataException();
            var entries = JsonSerializer.Deserialize<Entry[]>(stream, JsonOptions.Compact);
            if (entries is null || entries.Length > 29) throw new InvalidDataException();
            DateOnly previous = default;
            foreach (var row in entries)
            {
                if (row is null || row.Day <= previous || row.Total <= 0 || row.Cached < 0 ||
                    row.Output < 0 || row.Output > row.Total - row.Cached)
                    throw new InvalidDataException();
                previous = row.Day;
            }
            return entries;
        }
        catch (FileNotFoundException) { return []; }
    }

    private static void Write(string path, Entry[] rows, CancellationToken cancellation)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                JsonSerializer.Serialize(stream, rows, JsonOptions.Compact);
                if (stream.Length > MaximumBytes) throw new InvalidDataException();
                stream.Flush(flushToDisk: true);
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
