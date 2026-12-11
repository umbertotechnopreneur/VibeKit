using VibeKit.StudioControls.Core;

internal static class ManagedAiCleanupTests
{
    public static Task Scope()
    {
        var root = Directory.CreateTempSubdirectory("studio-ai-cleanup-").FullName;
        try
        {
            string samples = Path.Combine(root, "DubbingSamples");
            string library = Path.Combine(root, "tools", "shared-models");
            foreach (string folder in new[] { samples, library })
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "keep"), "user data");
            }
            foreach (var relative in ManagedAiCleanup.WindowsFolders)
            {
                string folder = Path.Combine(root, relative, "nested");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "cache"), "synthetic");
                if (!ManagedAiCleanup.RemoveWindowsFolder(root, relative) ||
                    ManagedAiCleanup.RemoveWindowsFolder(root, relative))
                    throw new Exception("Cleanup must remove a managed folder once.");
            }
            if (!File.Exists(Path.Combine(samples, "keep")) || !File.Exists(Path.Combine(library, "keep")))
                throw new Exception("Cleanup changed user files outside the managed folders.");
            try { ManagedAiCleanup.RemoveWindowsFolder(root, "DubbingSamples"); }
            catch (ArgumentException) { return Task.CompletedTask; }
            throw new Exception("Cleanup accepted an unmanaged folder.");
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
