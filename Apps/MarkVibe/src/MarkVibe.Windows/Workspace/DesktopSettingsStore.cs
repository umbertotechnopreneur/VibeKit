/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; desktop settings persistence
 * Human guidance: separate data storage from workspace and shell services
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.IO;
using System.Text.Json;
using MarkVibe.Core;
using MarkVibe.Native;

namespace MarkVibe.Windows;

/// <summary>Reads and atomically writes the desktop settings of one local profile.</summary>
internal sealed class DesktopSettingsStore(string dataDirectory)
{
    internal const int MaximumFolders = 64;
    private const int MaximumFileBytes = 262144;
    private readonly string _path = Path.Combine(dataDirectory, "desktop-settings.json");
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private long _nextRevision;
    private long _committedRevision;

    /// <summary>Loads validated settings and transfers ownership of the ordered folder choices to the caller.</summary>
    public (Preferences Preferences, ShellLayout Layout, Dictionary<string, ReaderAppearance> FolderAppearance) Load()
    {
        var preferences = new Preferences();
        var layout = new ShellLayout();
        var folders = new Dictionary<string, ReaderAppearance>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(_path) && new FileInfo(_path).Length <= MaximumFileBytes)
            {
                var saved = Wire.Decode<Settings>(File.ReadAllText(_path));
                preferences = (saved.Preferences ?? new()).Validated();
                layout = saved.Layout?.Validated() ?? new();
                foreach (var pair in (saved.FolderAppearance ?? []).Take(MaximumFolders))
                {
                    if (pair.Value != null)
                    {
                        folders[pair.Key] = pair.Value;
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            DesktopLog.Write("warning", "desktop-settings.read-failed");
        }
        return (preferences, layout, folders);
    }

    /// <summary>Captures folder choices before waiting and skips older snapshots only after a newer one reaches disk.</summary>
    public async Task SaveAsync(Preferences preferences, ShellLayout layout,
        IReadOnlyDictionary<string, ReaderAppearance> folderAppearance, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var revision = Interlocked.Increment(ref _nextRevision);
        var snapshot = new Settings(preferences, layout, new(folderAppearance, StringComparer.Ordinal));
        await _writeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (revision > _committedRevision)
            {
                await AtomicFile.WriteTextAsync(_path, Wire.Encode(snapshot), token).ConfigureAwait(false);
                _committedRevision = revision;
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Describes the on-disk camel-case settings fields, including absent or null fields when reading.</summary>
    private sealed record Settings(Preferences? Preferences, ShellLayout? Layout, Dictionary<string, ReaderAppearance>? FolderAppearance);
}
