using System.IO.Compression;
using System.Runtime.InteropServices;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public static class Diagnostics
{
    public static string DirectoryPath => Path.Combine(LocalSettings.DirectoryPath, "Logs");
    private static string LogPath => Path.Combine(DirectoryPath, "studio.log");

    public static void Initialize()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Record("process.unhandled", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => Record("task.unobserved", args.Exception);
        Record("startup");
    }

    public static void Record(string operation, Exception? error = null, double? elapsedMs = null)
    {
        StudioLog.Open(LogPath);
        StudioLog.Event("winui", operation, error is null ? "event" : "failed", error, elapsedMs);
    }

    public static void Export(string destination)
    {
        using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        foreach (string source in Directory.Exists(DirectoryPath)
            ? Directory.EnumerateFiles(DirectoryPath, "studio*.log") : [])
        {
            var name = Path.GetFileName(source);
            if (name != "studio.log" && !System.Text.RegularExpressions.Regex.IsMatch(name, @"^studio_[0-9]+\.log$")) continue;
            using var input = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var entry = archive.CreateEntry(name).Open();
            input.CopyTo(entry);
        }
        using var writer = new StreamWriter(archive.CreateEntry("environment.txt").Open());
        writer.WriteLine("Studio Controls / Windows");
        writer.WriteLine(RuntimeInformation.FrameworkDescription);
        writer.WriteLine(RuntimeInformation.OSDescription);
        writer.WriteLine("Settings, passwords, project text and OBS configuration are excluded.");
    }
}
