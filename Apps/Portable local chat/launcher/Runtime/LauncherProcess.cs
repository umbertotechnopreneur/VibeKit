using System.Diagnostics;
using System.Reflection;

namespace PortableLocalChat;

internal static class LauncherProcess
{
    public static string Executable =>
        Environment.ProcessPath ?? throw new InvalidOperationException("Cannot find the launcher executable.");

    public static ProcessStartInfo CreateStartInfo(string root)
    {
        var executable = Executable;
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        // The published kit uses an apphost. An SDK invocation may use dotnet
        // directly, which needs the entry assembly before the worker command.
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var entry = Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrEmpty(entry))
                throw new InvalidOperationException("Cannot find the launcher assembly for the worker.");
            info.ArgumentList.Add(entry);
        }
        return info;
    }
}
