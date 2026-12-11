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
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKey(path, throwOnMissingSubKey: false);
        }
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void ReplacesOnlyOrphanedSuiteEntry()
    {
        string name = "Nostalgia.SignInCheck." + Guid.NewGuid().ToString("N");
        string root = @"Software\VibeWare\" + name;
        string runPath = root + @"\Run";
        string approvalPath = root + @"\Approval";
        string directory = Path.Combine(Path.GetTempPath(), name);
        string exe = Path.Combine(directory, "Nostalgia.exe");
        string oldExe = Path.Combine(directory, "NostalgiaLauncher.exe");
        string command = $"\"{oldExe}\" {WindowsSignIn.StartArgument}";
        var signIn = new WindowsSignIn(name, exe, "NostalgiaLauncher.exe", runPath, approvalPath);
        using var run = Registry.CurrentUser.CreateSubKey(runPath);
        using var approval = Registry.CurrentUser.CreateSubKey(approvalPath);
        try
        {
            run.SetValue(name, command);
            approval.SetValue(name, new byte[] { 3 }, RegistryValueKind.Binary);
            signIn.SetEnabled(true);
            Expect((string?)run.GetValue(name) == command, "A Windows-disabled entry must stay untouched.");
            approval.DeleteValue(name);
            signIn.SetEnabled(true);
            Expect(signIn.Read().Enabled, "The new executable should replace the orphaned suite entry.");
            signIn.Remove();
            using (var stored = Registry.CurrentUser.OpenSubKey(runPath))
                Expect(stored?.GetValue(name) is null, "Disabling startup should remove the new entry.");

            string other = $"\"{Path.Combine(directory, "Other.exe")}\" {WindowsSignIn.StartArgument}";
            run.SetValue(name, other);
            try
            {
                signIn.SetEnabled(true);
            }
            catch (InvalidOperationException)
            {
                Expect((string?)run.GetValue(name) == other, "An unrelated entry should remain untouched.");
                return;
            }
            throw new InvalidOperationException("An unrelated startup command was accepted.");
        }
        finally
        {
            run.Dispose();
            approval.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }
}
