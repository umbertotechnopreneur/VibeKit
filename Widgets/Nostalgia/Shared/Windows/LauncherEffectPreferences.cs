// SPDX-License-Identifier: MIT
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace Tools.Widgets;

public static class LauncherEffectPreferences
{
    private const string EffectsKey = @"Software\VibeWare\Nostalgia\Launcher\Effects";

    public static bool? Read(string product) => Read(product, EffectsKey);
    public static void Save(string product, bool enabled) => Save(product, enabled, EffectsKey);
    public static void Seed(string product, bool enabled) => Seed(product, enabled, EffectsKey);

    internal static bool? Read(string product, string keyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return ReadValue(key, product);
    }

    private static bool? ReadValue(RegistryKey? key, string product) =>
        key?.GetValue(product, null, RegistryValueOptions.DoNotExpandEnvironmentNames) switch
        {
            null => null,
            0 => false,
            1 => true,
            _ => throw new InvalidDataException($"The saved launcher state for {product} must be a DWORD of 0 or 1.")
        };

    internal static void Save(string product, bool enabled, string keyPath) =>
        Write(product, enabled, keyPath, onlyIfMissing: false);

    internal static void Seed(string product, bool enabled, string keyPath) =>
        Write(product, enabled, keyPath, onlyIfMissing: true);

    private static void Write(string product, bool enabled, string keyPath, bool onlyIfMissing)
    {
        // Registry values are atomic. The mutex also makes a seed's check-and-set atomic
        // with an explicit switch change, including writes from another session of this user.
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new InvalidOperationException("The current Windows user is unavailable.");
        using var writer = new Mutex(false, $@"Global\VibeWare.Nostalgia.Launcher.Effects.{sid}");
        try
        {
            if (!writer.WaitOne(TimeSpan.FromSeconds(1)))
                throw new IOException("The launcher settings are busy. Try again.");
        }
        catch (AbandonedMutexException) { } // The previous writer exited. This thread now owns the mutex.
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(keyPath);
            if (!onlyIfMissing || ReadValue(key, product) is null)
                key.SetValue(product, enabled ? 1 : 0, RegistryValueKind.DWord);
        }
        finally { writer.ReleaseMutex(); }
    }

    public static bool LauncherManagesSignIn(string product, string productFolder) =>
        LauncherManagesSignIn(product, productFolder, Environment.ProcessPath, EffectsKey,
            launcher => new WindowsSignIn("Nostalgia", launcher).Read().Enabled);

    internal static bool LauncherManagesSignIn(string product, string productFolder, string? effectExecutable,
        string keyPath, Func<string, bool> launcherEnabled)
    {
        try
        {
            if (effectExecutable is null || Read(product, keyPath) is null) return false;
            var install = Directory.GetParent(effectExecutable)?.Parent;
            if (install is null || !string.Equals(Path.GetFileName(Path.GetDirectoryName(effectExecutable)),
                productFolder, StringComparison.OrdinalIgnoreCase)) return false;

            var launcherDirectory = Path.Combine(install.FullName, "Nostalgia");
            var launcher = Path.Combine(launcherDirectory, "NostalgiaLauncher.exe");
            if (!File.Exists(launcher) || !launcherEnabled(launcher)) return false;
            var catalog = JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(Path.Combine(launcherDirectory, "executables.json")));
            return catalog is not null && catalog.TryGetValue(product, out var filename) &&
                string.Equals(filename, Path.GetFileName(effectExecutable), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or SecurityException or InvalidOperationException or JsonException)
        {
            // If the launcher cannot restore this effect, keep its independent sign-in behavior.
            return false;
        }
    }
}
