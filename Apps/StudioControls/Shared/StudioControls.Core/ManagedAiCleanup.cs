namespace VibeKit.StudioControls.Core;

internal static class ManagedAiCleanup
{
    internal static readonly IReadOnlyList<string> WindowsFolders =
        Array.AsReadOnly(new[] { "SubtitleTools", "translation", "DubbingTools", Path.Combine("tools", "ollama") });

    internal static bool RemoveWindowsFolder(string root, string relative)
    {
        if (!WindowsFolders.Contains(relative, StringComparer.Ordinal))
            throw new ArgumentException("The folder is not a managed AI download.", nameof(relative));

        string basePath = Path.GetFullPath(root);
        string folder = Path.GetFullPath(Path.Combine(basePath, relative));
        if (!folder.StartsWith(Path.TrimEndingDirectorySeparator(basePath) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new IOException("The folder is outside the Studio Controls data directory.");

        // Check each component, so a redirected tools or data folder cannot redirect deletion.
        for (DirectoryInfo? item = new(folder); item is not null; item = item.Parent)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(item.FullName); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
            if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("The folder or one of its parents is redirected.");
        }
        Directory.Delete(folder, recursive: true);
        return true;
    }
}
