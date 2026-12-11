namespace VibeKit.StudioControls.Core;

public sealed record Framing(double Zoom = 1, double X = 0, double Y = 0);

public sealed record TimerSettings(
    bool Large = false, bool ShowNext = true, bool ShowTotal = true, bool ShowNote = false,
    bool ShowObs = true, bool RecordCountdown = true, bool EndWarning = true,
    int WarningSeconds = 5, int FreeSeconds = 180);

public sealed record StudioPreferences : IValidatedSettings
{
    public static IReadOnlyList<string> PresetNames { get; } = Array.AsReadOnly(new[] { "Overview", "Detail", "Close-up" });
    public TimerSettings Timer { get; init; } = new();
    public IReadOnlyDictionary<string, Framing> ScreenPresets { get; init; } = new Dictionary<string, Framing>
    {
        ["Overview"] = new(), ["Detail"] = new(2), ["Close-up"] = new(3)
    };

    public void Validate()
    {
        if (Timer is null || Timer.WarningSeconds is < 1 or > 60 || Timer.FreeSeconds is < 1 or > 86400)
            throw new ArgumentException("Invalid timer duration.");
        if (ScreenPresets is null || ScreenPresets.Count != PresetNames.Count)
            throw new ArgumentException("Invalid screen presets.");
        foreach (string name in PresetNames)
        {
            if (!ScreenPresets.TryGetValue(name, out var frame) || frame is null ||
                !double.IsFinite(frame.Zoom) || frame.Zoom is < 1 or > 4 ||
                !double.IsFinite(frame.X) || frame.X is < -100 or > 100 ||
                !double.IsFinite(frame.Y) || frame.Y is < -100 or > 100)
                throw new ArgumentException("Invalid screen position.");
        }
    }
}

public sealed partial class StudioLiveModel
{
    public StudioPreferences Preferences { get; private set; } = new();
    private string? preferencesPath;
    private readonly SemaphoreSlim preferencesWrites = new(1, 1);

    public StudioPreferences LoadPreferences(string path)
    {
        if (!preferencesWrites.Wait(0)) throw new IOException("Preferences are being saved.");
        try
        {
            preferencesPath = Path.GetFullPath(path);
            return Preferences = SettingsStore.Load<StudioPreferences>(preferencesPath);
        }
        finally { preferencesWrites.Release(); }
    }

    public Task<StudioPreferences> SaveTimerAsync(TimerSettings timer, CancellationToken token = default) =>
        SavePreferencesAsync(current => current with { Timer = timer }, token);

    public Task<StudioPreferences> SavePresetAsync(string name, Framing frame, CancellationToken token = default)
    {
        if (!StudioPreferences.PresetNames.Contains(name, StringComparer.Ordinal))
            throw new ArgumentException("Unknown screen preset.", nameof(name));
        return SavePreferencesAsync(current =>
        {
            var frames = new Dictionary<string, Framing>(current.ScreenPresets) { [name] = frame };
            return current with { ScreenPresets = frames };
        }, token);
    }

    private async Task<StudioPreferences> SavePreferencesAsync(Func<StudioPreferences, StudioPreferences> edit, CancellationToken token)
    {
        await preferencesWrites.WaitAsync(token).ConfigureAwait(false);
        try
        {
            string path = preferencesPath ?? throw new InvalidOperationException("Open preferences before editing.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Another instance may have saved a different slot since this window opened.
            using var writer = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            var updated = edit(SettingsStore.Load<StudioPreferences>(path));
            await SettingsStore.SaveAsync(path, updated, token).ConfigureAwait(false);
            return Preferences = updated;
        }
        finally { preferencesWrites.Release(); }
    }
}
