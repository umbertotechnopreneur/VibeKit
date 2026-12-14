using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenAIUsage;

public readonly record struct LocalTokenDay(DateOnly Day, TokenInterval? Tokens)
{
    public bool FromArchive { get; init; }
}

/// <summary>Completed intervals for the local Codex profile. Days are local calendar days, oldest first.</summary>
public sealed record LocalTokenHistory(DateTimeOffset Through, TokenInterval?[] Intervals, bool Partial)
{
    public const int Minutes = 10;
    public const int Count = 24 * 60 / Minutes;
    public int IntervalMinutes { get; init; } = Minutes;
    public LocalTokenDay[] Days { get; init; } = [];
    public bool ArchiveUnavailable { get; init; }
    internal IReadOnlyDictionary<string, TokenInterval>?[] Projects { get; init; } = [];

    public IReadOnlyDictionary<string, TokenInterval> ProjectsAt(DateTimeOffset start)
    {
        var elapsed = start - Through.AddDays(-1);
        if (elapsed >= TimeSpan.Zero && start < Through)
        {
            int index = (int)(elapsed.Ticks / TimeSpan.FromMinutes(IntervalMinutes).Ticks);
            if (index < Projects.Length && Projects[index] is { } totals) return totals;
        }
        return ReadOnlyDictionary<string, TokenInterval>.Empty;
    }

    internal static void ValidateInterval(int minutes)
    {
        if (minutes is not (3 or 5 or 10)) throw new ArgumentOutOfRangeException(nameof(minutes));
    }

    public static DateTimeOffset Boundary(DateTimeOffset now, TimeZoneInfo zone, int minutes = Minutes)
    {
        ValidateInterval(minutes);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        return local.AddTicks(-(local.Ticks % TimeSpan.FromMinutes(minutes).Ticks)).ToUniversalTime();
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
/// Owned by the widget. Read only on demand, on a worker thread. Retain numeric observations,
/// project labels and cursors in memory so reopening doesn't require replaying gigabytes of JSONL.
/// </summary>
public sealed class LocalTokenReader
{
    private const int MaxRecords = 300_000;
    private const int MaxFiles = 4096;
    private const int BufferSize = 64 * 1024;
    private const int PrefixSize = 384;
    private readonly Lock gate = new();
    private readonly Dictionary<string, Cursor> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly byte[] block = new byte[BufferSize], line = new byte[BufferSize];
    private readonly string? stateDirectory;
    private string? profile;
    private int retainedDays;

    public LocalTokenReader(string? stateDirectory = null) => this.stateDirectory = stateDirectory;

    private sealed record Project(string Label, string Id)
    {
        public static readonly Project Unknown = new("Unknown project", "");
    }

    private readonly record struct Observation(DateTimeOffset At, TokenInterval Cumulative, TokenInterval Delta, Project Project);
    private sealed class Cursor
    {
        public long Position;
        public long Length;
        public DateTime Modified;
        public TokenInterval? Previous;
        public DateTimeOffset? LastGap;
        public DateTimeOffset? LastDiscarded;
        public Project CurrentProject = Project.Unknown;
        public readonly List<Observation> Observations = [];
    }

    public LocalTokenHistory Read(DateTimeOffset through, CancellationToken cancellation,
        int intervalMinutes = LocalTokenHistory.Minutes, TimeZoneInfo? reportingZone = null, int dayCount = 0)
    {
        LocalTokenHistory.ValidateInterval(intervalMinutes);
        if (dayCount is < 0 or > 30) throw new ArgumentOutOfRangeException(nameof(dayCount));
        var zone = reportingZone ?? TimeZoneInfo.Local;
        lock (gate)
        {
            cancellation.ThrowIfCancellationRequested();
            var configured = Environment.GetEnvironmentVariable("CODEX_HOME");
            string home = string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")
                : Path.GetFullPath(configured);
            if (profile != home)
            {
                files.Clear();
                retainedDays = 0;
            }
            profile = home;
            retainedDays = Math.Max(retainedDays, dayCount);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(through, zone).DateTime);
            var days = new LocalTokenDay[dayCount];
            for (int i = 0; i < dayCount; i++) days[i] = new(today.AddDays(1 - dayCount + i), null);
            var intervals = new TokenInterval?[24 * 60 / intervalMinutes];
            var intervalStart = through.AddDays(-1);
            var from = StartOfHistory(today, dayCount, intervalStart, zone);
            var retainFrom = StartOfHistory(today, retainedDays, intervalStart, zone);
            var byProject = new Dictionary<Project, TokenInterval>?[intervals.Length];
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            LocalTokenHistory Snapshot(bool incomplete)
            {
                bool failed = days.Length > 0 && stateDirectory is not null &&
                    !LocalTokenDayArchive.Merge(stateDirectory, home, zone, days, incomplete, cancellation);
                return new(through, intervals, incomplete)
                {
                    IntervalMinutes = intervalMinutes, Days = days, ArchiveUnavailable = failed,
                    Projects = ProjectLabels(byProject, labels)
                };
            }
            if (OperatingSystem.IsWindows())
            {
                if (home.StartsWith(@"\\", StringComparison.Ordinal) ||
                    new DriveInfo(Path.GetPathRoot(home)!).DriveType == DriveType.Network)
                    return Snapshot(true);
                var profileDirectory = new DirectoryInfo(home);
                if (profileDirectory.Exists && (profileDirectory.Attributes & FileAttributes.ReparsePoint) != 0)
                    return Snapshot(true);
            }

            // Bound cached observations across all files, including the open
            // interval. A limit on the displayed buckets alone would not bound the cache.
            int remaining = MaxRecords;
            foreach (var cached in files.Values)
            {
                cancellation.ThrowIfCancellationRequested();
                if (cached.Observations.RemoveAll(x => x.At < retainFrom) > 0)
                    cached.LastDiscarded = retainFrom.AddTicks(-1);
                remaining -= cached.Observations.Count;
            }
            bool partial = false;
            var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Two copies of the same event may have different deltas if one copy starts
            // mid-session. Its time and cumulative counters are identical in both.
            var distinct = new HashSet<(DateTimeOffset At, TokenInterval Cumulative)>();
            long windowTotal = 0;
            long intervalTicks = TimeSpan.FromMinutes(intervalMinutes).Ticks;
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
                            if (file.LastWriteTimeUtc < from.UtcDateTime && cursor is null) continue;
                            if (file.LastWriteTimeUtc < retainFrom.UtcDateTime &&
                                (cursor is null || (cursor.Length == file.Length && cursor.Observations.Count == 0)))
                                continue;
                            if (!current.Add(file.Name)) continue;
                            if (current.Count > MaxFiles)
                            {
                                partial = true;
                                break;
                            }
                            try
                            {
                                if (cursor is null || cursor.LastDiscarded >= from ||
                                    file.Length < Math.Max(cursor.Length, cursor.Position) ||
                                    (file.Length == cursor.Length && file.LastWriteTimeUtc != cursor.Modified))
                                {
                                    remaining += cursor?.Observations.Count ?? 0;
                                    files[file.Name] = cursor = new Cursor();
                                }
                                if (file.Length > cursor.Length)
                                    ReadAppend(file, cursor, retainFrom, through, ref remaining, cancellation);
                                partial |= cursor.LastGap >= from;
                                foreach (var item in cursor.Observations)
                                {
                                    cancellation.ThrowIfCancellationRequested();
                                    if (item.At < from || item.At >= through || !distinct.Add((item.At, item.Cumulative))) continue;
                                    if (item.Delta.Total > long.MaxValue - windowTotal)
                                    {
                                        partial = true;
                                        continue;
                                    }
                                    windowTotal += item.Delta.Total;
                                    if (days.Length > 0)
                                    {
                                        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(item.At, zone).DateTime);
                                        int day = date.DayNumber - days[0].Day.DayNumber;
                                        if ((uint)day < days.Length)
                                            days[day] = new(date, days[day].Tokens.GetValueOrDefault() + item.Delta);
                                    }
                                    if (item.At < intervalStart) continue;
                                    int index = (int)((item.At - intervalStart).Ticks / intervalTicks);
                                    var old = intervals[index].GetValueOrDefault();
                                    intervals[index] = old + item.Delta;
                                    var projects = byProject[index] ??= [];
                                    projects[item.Project] = projects.GetValueOrDefault(item.Project) + item.Delta;
                                    if (!labels.TryAdd(item.Project.Label, item.Project.Id) &&
                                        labels[item.Project.Label] != item.Project.Id)
                                        labels[item.Project.Label] = "*";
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
                return Snapshot(partial);
            }
            finally
            {
                // The scratch buffers can contain unrelated bytes from the same session file.
                Array.Clear(block);
                Array.Clear(line);
            }
        }
    }

    private static DateTimeOffset StartOfHistory(DateOnly today, int dayCount, DateTimeOffset intervalStart, TimeZoneInfo zone)
    {
        if (dayCount == 0) return intervalStart;
        var midnight = today.AddDays(1 - dayCount).ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(midnight)) midnight = midnight.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(midnight) ? zone.GetAmbiguousTimeOffsets(midnight).Max() : zone.GetUtcOffset(midnight);
        var firstInstant = new DateTimeOffset(midnight, offset);
        return firstInstant < intervalStart ? firstInstant : intervalStart;
    }

    private static IReadOnlyDictionary<string, TokenInterval>?[] ProjectLabels(
        Dictionary<Project, TokenInterval>?[] groups, Dictionary<string, string> labels)
    {
        var result = new IReadOnlyDictionary<string, TokenInterval>?[groups.Length];
        for (int index = 0; index < groups.Length; index++)
        {
            if (groups[index] is not { } group) continue;
            var row = new Dictionary<string, TokenInterval>(StringComparer.OrdinalIgnoreCase);
            foreach (var (project, amount) in group)
            {
                // Only disambiguate collisions. Never disclose the parent folder in a label.
                string name = labels[project.Label] == "*" && project != Project.Unknown
                    ? $"{project.Label} [{project.Id[..8]}]" : project.Label;
                row[name] = row.GetValueOrDefault(name) + amount;
            }
            result[index] = new ReadOnlyDictionary<string, TokenInterval>(row);
        }
        return result;
    }

    private void ReadAppend(FileInfo file, Cursor cursor, DateTimeOffset from, DateTimeOffset through,
        ref int remaining, CancellationToken cancellation)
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
                    ReadRecord(record, false, cursor, from, through, ref remaining);
                }
                else
                {
                    int copy = Math.Min(line.Length - used, end - start);
                    if (copy > 0) Buffer.BlockCopy(block, start, line, used, copy);
                    oversized |= copy < end - start;
                    used += copy;
                    if (newline < 0) break;
                    ReadRecord(line.AsMemory(0, used), oversized, cursor, from, through, ref remaining);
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

    private static void ReadRecord(ReadOnlyMemory<byte> record, bool oversized, Cursor cursor,
        DateTimeOffset from, DateTimeOffset through, ref int remaining)
    {
        var prefix = record.Span[..Math.Min(PrefixSize, record.Length)];
        if (prefix.IndexOf("\"event_msg\""u8) >= 0 && prefix.IndexOf("\"token_count\""u8) >= 0)
        {
            if (oversized) MarkGap(cursor, through);
            else Parse(record, cursor, from, through, ref remaining);
        }
        else if (prefix.IndexOf("\"session_meta\""u8) >= 0 || prefix.IndexOf("\"turn_context\""u8) >= 0)
        {
            // A turn can switch working directory. Only the cwd field is decoded.
            ReadProject(record.Span, cursor);
        }
    }

    private static void ReadProject(ReadOnlySpan<byte> bytes, Cursor cursor)
    {
        try
        {
            // Session metadata can be larger than the buffer. Read its prefix without
            // constructing a JSON tree or materializing instructions or tool definitions.
            var reader = new Utf8JsonReader(bytes, isFinalBlock: false, state: default);
            bool metadata = false, payload = false;
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName) continue;
                if (reader.CurrentDepth == 1 && reader.ValueTextEquals("type"u8))
                {
                    if (!reader.Read() || reader.TokenType != JsonTokenType.String) return;
                    metadata = reader.ValueTextEquals("session_meta"u8) || reader.ValueTextEquals("turn_context"u8);
                    if (!metadata) return;
                }
                else if (reader.CurrentDepth == 1)
                    payload = reader.ValueTextEquals("payload"u8);
                else if (metadata && payload && reader.CurrentDepth == 2 && reader.ValueTextEquals("cwd"u8))
                {
                    if (!reader.Read() || reader.TokenType != JsonTokenType.String || reader.ValueSpan.Length > 4096)
                    {
                        cursor.CurrentProject = Project.Unknown;
                        return;
                    }
                    var path = reader.GetString()!.Replace('\\', '/').TrimEnd('/');
                    if (path.StartsWith("//?/", StringComparison.Ordinal)) path = path[4..];
                    string label = path[(path.LastIndexOf('/') + 1)..];
                    if (string.IsNullOrWhiteSpace(label) || label is "." or ".." ||
                        label.EndsWith(':') || label.Length > 255 || label.Any(char.IsControl))
                    {
                        cursor.CurrentProject = Project.Unknown;
                        return;
                    }
                    if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
                    string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)).AsSpan(0, 12));
                    if (cursor.CurrentProject.Id != id) cursor.CurrentProject = new(label, id);
                    return;
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            cursor.CurrentProject = Project.Unknown;
        }
    }

    private static void MarkGap(Cursor cursor, DateTimeOffset through)
    {
        // Do not charge an unreadable interval's cumulative difference to the next bucket.
        cursor.LastGap = through;
        cursor.Previous = null;
    }

    private static void Parse(ReadOnlyMemory<byte> bytes, Cursor cursor, DateTimeOffset from, DateTimeOffset through,
        ref int remaining)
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
            if (at < from)
            {
                if (cursor.LastDiscarded is null || at > cursor.LastDiscarded) cursor.LastDiscarded = at;
                return;
            }
            if (previous == total) return;

            // Quota-only updates can repeat the previous usage. Never sum cumulative totals or
            // charge a resumed/forked session's inherited prompt to its first observation.
            var delta = previous is { } p && total.Total >= p.Total && total.Cached >= p.Cached && total.Output >= p.Output
                ? new TokenInterval(total.Total - p.Total, total.Cached - p.Cached, total.Output - p.Output)
                : ReadCounter(info.GetProperty("last_token_usage"));
            if (delta.Total > total.Total || delta.Cached > total.Cached || delta.Output > total.Output ||
                delta.NewInput < 0 || delta.NewInput > total.NewInput)
            {
                MarkGap(cursor, through);
                return;
            }
            if (delta.Total == 0) return;
            if (remaining == 0)
            {
                MarkGap(cursor, through);
                return;
            }
            remaining--;
            cursor.Observations.Add(new(at, total, delta, cursor.CurrentProject));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            MarkGap(cursor, through);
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
