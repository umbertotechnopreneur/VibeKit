using System.Text.Json;

namespace OpenAIUsage;

/// <summary>Completed ten-minute intervals for the local Codex profile, not account billing.</summary>
public sealed record LocalTokenHistory(DateTimeOffset Through, TokenInterval?[] Intervals, bool Partial)
{
    public const int Minutes = 10;
    public const int Count = 24 * 60 / Minutes;

    public static DateTimeOffset Boundary(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        return local.AddTicks(-(local.Ticks % TimeSpan.FromMinutes(Minutes).Ticks)).ToUniversalTime();
    }
}

public readonly record struct TokenInterval(long Total, long Cached, long Output)
{
    public long NewInput => Total - Cached - Output;
    public long Value(bool excludeCache) => excludeCache ? Total - Cached : Total;
    public static TokenInterval operator +(TokenInterval a, TokenInterval b) =>
        new(checked(a.Total + b.Total), checked(a.Cached + b.Cached), checked(a.Output + b.Output));
}

/// <summary>
/// Owned by the widget. Read only on demand, on a worker thread. Retain numeric observations and
/// cursors in memory so reopening the recorder doesn't require replaying gigabytes of JSONL.
/// </summary>
public sealed class LocalTokenReader
{
    private const int MaxRecords = 100_000;
    private const int MaxFiles = 4096;
    private const int BufferSize = 64 * 1024;
    private const int PrefixSize = 384;
    private readonly Lock gate = new();
    private readonly Dictionary<string, Cursor> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly byte[] block = new byte[BufferSize], line = new byte[BufferSize];
    private string? profile;
    private DateTimeOffset? earliest;

    private readonly record struct Observation(DateTimeOffset At, TokenInterval Cumulative, TokenInterval Delta);
    private sealed class Cursor
    {
        public long Position;
        public long Length;
        public DateTime Modified;
        public TokenInterval? Previous;
        public DateTimeOffset? LastGap;
        public readonly List<Observation> Observations = [];
    }

    public LocalTokenHistory Read(DateTimeOffset through, CancellationToken cancellation)
    {
        lock (gate)
        {
            cancellation.ThrowIfCancellationRequested();
            var configured = Environment.GetEnvironmentVariable("CODEX_HOME");
            string home = string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")
                : Path.GetFullPath(configured);
            var from = through.AddDays(-1);
            if (earliest > from || profile != home) files.Clear();
            earliest = from;
            profile = home;
            var intervals = new TokenInterval?[LocalTokenHistory.Count];
            if (OperatingSystem.IsWindows())
            {
                if (home.StartsWith(@"\\", StringComparison.Ordinal) ||
                    new DriveInfo(Path.GetPathRoot(home)!).DriveType == DriveType.Network)
                    return new(through, intervals, true);
                var profileDirectory = new DirectoryInfo(home);
                if (profileDirectory.Exists && (profileDirectory.Attributes & FileAttributes.ReparsePoint) != 0)
                    return new(through, intervals, true);
            }

            // Bound cached observations across all files, including the open ten-minute
            // interval. A limit on the displayed buckets alone would not bound the cache.
            int remaining = MaxRecords;
            foreach (var cached in files.Values)
            {
                cached.Observations.RemoveAll(x => x.At < from);
                remaining -= cached.Observations.Count;
            }
            bool partial = false;
            var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Two copies of the same event may have different deltas if one copy starts
            // mid-session. Its time and cumulative counters are identical in both.
            var distinct = new HashSet<(DateTimeOffset At, TokenInterval Cumulative)>();
            long windowTotal = 0;
            long intervalTicks = TimeSpan.FromMinutes(LocalTokenHistory.Minutes).Ticks;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false, MaxRecursionDepth = 5
            };
            try
            {
                foreach (string directory in new[] { "sessions", "archived_sessions" })
                {
                    var folder = new DirectoryInfo(Path.Combine(home, directory));
                    try
                    {
                        // EnumerationOptions skips nested reparse points, not the root itself.
                        if ((File.GetAttributes(folder.FullName) & FileAttributes.ReparsePoint) != 0)
                        {
                            partial = true;
                            continue;
                        }
                        foreach (var file in folder.EnumerateFiles("rollout-*.jsonl", options))
                        {
                            cancellation.ThrowIfCancellationRequested();
                            files.TryGetValue(file.Name, out var cursor);
                            // Windows may defer the final modification time until the writer closes.
                            if (file.LastWriteTimeUtc < from.UtcDateTime &&
                                (cursor is null || (cursor.Length == file.Length && cursor.Observations.Count == 0)))
                                continue;
                            if (!current.Add(file.Name)) continue;
                            if (current.Count > MaxFiles) throw new InvalidDataException("Too many active session files.");
                            try
                            {
                                if (cursor is null || file.Length < Math.Max(cursor.Length, cursor.Position) ||
                                    (file.Length == cursor.Length && file.LastWriteTimeUtc != cursor.Modified))
                                {
                                    remaining += cursor?.Observations.Count ?? 0;
                                    files[file.Name] = cursor = new Cursor();
                                }
                                if (file.Length > cursor.Length)
                                    ReadAppend(file, cursor, from, ref remaining, cancellation);
                                partial |= cursor.LastGap >= from;
                                foreach (var item in cursor.Observations)
                                {
                                    if (item.At >= through || !distinct.Add((item.At, item.Cumulative))) continue;
                                    if (item.Delta.Total > long.MaxValue - windowTotal)
                                    {
                                        partial = true;
                                        continue;
                                    }
                                    windowTotal += item.Delta.Total;
                                    int index = (int)((item.At - from).Ticks / intervalTicks);
                                    var old = intervals[index].GetValueOrDefault();
                                    intervals[index] = old + item.Delta;
                                }
                            }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                            {
                                // A session can be moved into archived_sessions during this read.
                                current.Remove(file.Name);
                                partial = true;
                            }
                        }
                    }
                    catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { /* No sessions yet. */ }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { partial = true; }
                }
                foreach (var key in files.Keys.Where(k => !current.Contains(k)).ToArray()) files.Remove(key);
                return new(through, intervals, partial);
            }
            finally
            {
                // The scratch buffers can contain unrelated bytes from the same session file.
                Array.Clear(block);
                Array.Clear(line);
            }
        }
    }

    private void ReadAppend(FileInfo file, Cursor cursor, DateTimeOffset from, ref int remaining, CancellationToken cancellation)
    {
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        stream.Position = cursor.Position;
        long limit = file.Length;
        int used = 0;
        bool oversized = false;
        while (stream.Position < limit)
        {
            cancellation.ThrowIfCancellationRequested();
            int length = stream.Read(block, 0, (int)Math.Min(block.Length, limit - stream.Position));
            if (length == 0) throw new EndOfStreamException();
            int start = 0;
            while (start < length)
            {
                int newline = Array.IndexOf(block, (byte)'\n', start, length - start);
                int end = newline < 0 ? length : newline;
                if (used == 0 && newline >= 0)
                {
                    // Most lines fit entirely in this block. Inspect only their envelope;
                    // neither copy nor JSON-decode unrelated messages.
                    var record = block.AsMemory(start, end - start);
                    if (IsCounter(record.Span)) Parse(record, cursor, from, ref remaining);
                }
                else
                {
                    int copy = Math.Min(line.Length - used, end - start);
                    if (copy > 0) Buffer.BlockCopy(block, start, line, used, copy);
                    oversized |= copy < end - start;
                    used += copy;
                    if (newline < 0) break;
                    if (IsCounter(line.AsSpan(0, used)))
                    {
                        if (oversized) MarkGap(cursor, from);
                        else Parse(line.AsMemory(0, used), cursor, from, ref remaining);
                    }
                }
                start = end + 1;
                cursor.Position = stream.Position - length + start;
                used = 0;
                oversized = false;
            }
        }
        // A writer may still be appending the last line. Only advance past complete records.
        cursor.Modified = file.LastWriteTimeUtc;
        cursor.Length = limit;
    }

    private static bool IsCounter(ReadOnlySpan<byte> record)
    {
        var prefix = record[..Math.Min(PrefixSize, record.Length)];
        return prefix.IndexOf("\"event_msg\""u8) >= 0 && prefix.IndexOf("\"token_count\""u8) >= 0;
    }

    private static void MarkGap(Cursor cursor, DateTimeOffset from)
    {
        // Do not charge an unreadable interval's cumulative difference to the next bucket.
        cursor.LastGap = from.AddDays(1);
        cursor.Previous = null;
    }

    private static void Parse(ReadOnlyMemory<byte> bytes, Cursor cursor, DateTimeOffset from, ref int remaining)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (!root.GetProperty("type").ValueEquals("event_msg")) return;
            var payload = root.GetProperty("payload");
            if (!payload.GetProperty("type").ValueEquals("token_count") ||
                !payload.TryGetProperty("info", out var info) || info.ValueKind == JsonValueKind.Null) return;
            var at = root.GetProperty("timestamp").GetDateTimeOffset();
            var total = ReadCounter(info.GetProperty("total_token_usage"));
            var previous = cursor.Previous;
            cursor.Previous = total;
            if (previous == total || at < from) return;

            // Quota-only updates can repeat the previous usage. Never sum cumulative totals or
            // charge a resumed/forked session's inherited prompt to its first observation.
            var delta = previous is { } p && total.Total >= p.Total && total.Cached >= p.Cached && total.Output >= p.Output
                ? new TokenInterval(total.Total - p.Total, total.Cached - p.Cached, total.Output - p.Output)
                : ReadCounter(info.GetProperty("last_token_usage"));
            if (delta.Total > total.Total || delta.Cached > total.Cached || delta.Output > total.Output ||
                delta.NewInput < 0 || delta.NewInput > total.NewInput)
            {
                MarkGap(cursor, from);
                return;
            }
            if (delta.Total == 0) return;
            if (remaining == 0)
            {
                MarkGap(cursor, from);
                return;
            }
            remaining--;
            cursor.Observations.Add(new(at, total, delta));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            MarkGap(cursor, from);
        }
    }

    private static TokenInterval ReadCounter(JsonElement usage)
    {
        long total = usage.GetProperty("total_tokens").GetInt64();
        long cached = usage.GetProperty("cached_input_tokens").GetInt64();
        long output = usage.GetProperty("output_tokens").GetInt64();
        if (cached < 0 || output < 0 || cached > total || output > total - cached) throw new FormatException();
        return new(total, cached, output);
    }
}
