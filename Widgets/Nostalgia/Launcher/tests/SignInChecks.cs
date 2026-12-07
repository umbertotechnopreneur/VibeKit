// SPDX-License-Identifier: MIT
using Microsoft.Win32;
using Tools.Widgets;

internal static class SignInChecks
{
    internal static void SavedSwitches()
    {
        string path = @"Software\VibeWare.EffectSwitchChecks." + Guid.NewGuid().ToString("N");
        try
        {
            Expect(LauncherEffectPreferences.Read("Vignette", path) is null, "A fresh installation has no saved choice.");
            Parallel.Invoke(
                () => LauncherEffectPreferences.Save("Vignette", true, path),
                () => LauncherEffectPreferences.Save("WaterRipple", false, path));
            Expect(LauncherEffectPreferences.Read("Vignette", path) == true, "Vignette should restore enabled.");
            Expect(LauncherEffectPreferences.Read("WaterRipple", path) == false, "Water Ripple should restore disabled.");
            Expect(LauncherEffectPreferences.Read("RetroSound", path) is null, "Another effect should retain its own choice.");
            LauncherEffectPreferences.Seed("WaterRipple", true, path);
            Expect(LauncherEffectPreferences.Read("WaterRipple", path) == false, "Sign-in setup must preserve a saved off choice.");
            LauncherEffectPreferences.Seed("RetroSound", true, path);
            Expect(LauncherEffectPreferences.Read("RetroSound", path) == true, "Sign-in setup should record an unset choice.");
            LauncherEffectPreferences.Save("Vignette", false, path);
            Expect(LauncherEffectPreferences.Read("Vignette", path) == false, "The last confirmed choice should win.");
            Parallel.Invoke(
                () => LauncherEffectPreferences.Seed("CrtDegauss", true, path),
                () => LauncherEffectPreferences.Save("CrtDegauss", false, path));
            Expect(LauncherEffectPreferences.Read("CrtDegauss", path) == false, "Seeding must never overwrite a competing user choice.");
            using (var settings = Registry.CurrentUser.OpenSubKey(path, writable: true))
                settings!.SetValue("Vignette", "bad-data", RegistryValueKind.String);
            try
            {
                LauncherEffectPreferences.Read("Vignette", path);
                throw new InvalidOperationException("A damaged switch value must not become an on/off choice.");
            }
            catch (InvalidDataException) { }
            LauncherEffectPreferences.Save("Vignette", true, path);
            Expect(LauncherEffectPreferences.Read("Vignette", path) == true, "An explicit choice should repair damaged data.");
            StandaloneSignIn(path);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKey(path, throwOnMissingSubKey: false);
        }
    }

    private static void StandaloneSignIn(string keyPath)
    {
        var installation = Directory.CreateTempSubdirectory("NostalgiaSignInChecks-");
        try
        {
            var launcherDirectory = installation.CreateSubdirectory("Nostalgia");
            string launcher = Path.Combine(launcherDirectory.FullName, "NostalgiaLauncher.exe");
            string catalog = Path.Combine(launcherDirectory.FullName, "executables.json");
            string effect = Path.Combine(installation.CreateSubdirectory("Retro Terminal").FullName, "RetroStudio.exe");
            File.WriteAllText(launcher, "");
            File.WriteAllText(effect, "");
            File.WriteAllText(catalog, """{"RetroTerminal":"RetroStudio.exe"}""");
            bool Managed(bool startup = true) => LauncherEffectPreferences.LauncherManagesSignIn(
                "RetroTerminal", "Retro Terminal", effect, keyPath, path => startup && path == launcher);
            Expect(!Managed(), "With no saved choice the effect keeps its own sign-in behavior.");
            foreach (bool enabled in new[] { false, true })
            {
                LauncherEffectPreferences.Save("RetroTerminal", enabled, keyPath);
                Expect(Managed(), "The registered suite launcher owns either saved choice at sign-in.");
            }
            Expect(!Managed(startup: false), "Disabling suite startup should restore standalone startup.");
            File.WriteAllText(catalog, """{"RetroTerminal":"OtherStudio.exe"}""");
            Expect(!Managed(), "The suite must not take over an unrelated installation.");
            File.WriteAllText(catalog, """{"RetroTerminal":"RetroStudio.exe"}""");
            File.Delete(launcher);
            Expect(!Managed(), "An uninstalled launcher must leave standalone startup working.");
        }
        finally { installation.Delete(recursive: true); }
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
