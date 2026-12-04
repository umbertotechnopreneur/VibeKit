/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native Windows file pickers and explicit document exports
 * Human guidance: reuse the local file safeguards in the WinUI workspace
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using MarkVibe.Core;
using MarkVibe.Native;
using Microsoft.Win32.SafeHandles;
using Windows.Storage.Pickers;
using WinRT.Interop;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>A native breadcrumb segment captured from the active workspace and its current document.</summary>
internal sealed record DesktopFolderBreadcrumbItem(string WorkspaceId, string Label, string FullPath);

/// <summary>Owns native picker and export boundaries outside the reader and shell controls.</summary>
internal sealed class DesktopDocumentFiles(DesktopOptions options, DesktopWorkspaceModel model)
{
    private readonly SemaphoreSlim _exports = new(1, 1);

    /// <summary>Splits a selected Markdown path into its containing grant and initial document.</summary>
    internal (string Directory, string? Document) ResolveOpenLocation(string path, string kind)
    {
        if (kind == "folder")
        {
            return (path, null);
        }
        if (kind != "files" || !WorkspacePath.IsMarkdown(path))
        {
            throw new WorkspaceException("unsupported-file", "Choose a Markdown document.");
        }
        return (Path.GetDirectoryName(path)!, Path.GetFileName(path));
    }

    /// <summary>Checks whether the requested directory is already the active root.</summary>
    internal bool IsCurrentRoot(string directory) => model.Workspace is { } workspace &&
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).Equals(
            model.Files.Root(workspace.Info.Id), StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns a navigable parent only when the current workspace grants parent navigation.</summary>
    internal string? ParentDirectory => model.Workspace is { Info.Capabilities.CanOpenParent: true } workspace
        ? Directory.GetParent(model.Files.Root(workspace.Info.Id))?.FullName : null;

    /// <summary>Projects the real filesystem path of the open page's folder, or the workspace itself when no page is open.</summary>
    internal IReadOnlyList<DesktopFolderBreadcrumbItem> GetBreadcrumbFolders()
    {
        if (model.Workspace is not { } workspace)
        {
            return [];
        }
        var root = model.Files.Root(workspace.Info.Id);
        var directory = root;
        if (workspace.Document is { } document)
        {
            var relative = WorkspacePath.Normalize(document.Path, imported: true);
            directory = Path.GetDirectoryName(Path.Combine(root, relative))!;
        }
        var segments = new Stack<DesktopFolderBreadcrumbItem>();
        for (DirectoryInfo? folder = new(directory); folder != null; folder = folder.Parent)
        {
            var label = folder.Parent == null ? folder.FullName : folder.Name;
            segments.Push(new(workspace.Info.Id, label, folder.FullName));
            if (!workspace.Info.Capabilities.CanOpenParent && folder.FullName.Equals(root, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
        }
        return segments.ToArray();
    }

    /// <summary>Accepts only an explicitly selected folder still on this workspace's current breadcrumb.</summary>
    internal string? ResolveBreadcrumbFolder(DesktopFolderBreadcrumbItem selected)
    {
        var current = GetBreadcrumbFolders().FirstOrDefault(folder => folder.WorkspaceId == selected.WorkspaceId &&
            folder.FullPath.Equals(selected.FullPath, StringComparison.OrdinalIgnoreCase));
        return current == null ? null : NativeFiles.ValidateLocalFolder(current.FullPath);
    }

    /// <summary>Opens an explicitly selected, revalidated breadcrumb in Explorer without granting a new workspace.</summary>
    internal void RevealBreadcrumbFolder(DesktopFolderBreadcrumbItem selected)
    {
        if (!options.SmokeTest && ResolveBreadcrumbFolder(selected) is { } directory)
        {
            DesktopFileActions.OpenDirectoryInExplorer(directory);
        }
    }

    /// <summary>Resolves an inline filename against the active document, granted root and bounded catalog, in that order.</summary>
    internal ResolvedLink ResolveMarkdownLiteral(string workspaceId, string sourcePath, string literal)
    {
        if (model.Workspace is not { } workspace || workspace.Info.Id != workspaceId ||
            !workspace.Catalog.Cards.Any(card => card.Path == sourcePath))
        {
            throw new WorkspaceException("workspace-unavailable", "This page is unavailable in the opened folder.");
        }
        if (literal.Length is 0 or > 2048 || literal.Any(char.IsControl))
        {
            throw InvalidMarkdownLiteral();
        }
        var parts = literal.Trim().Split('#', 2);
        var path = Uri.UnescapeDataString(parts[0]).Replace('\\', '/');
        var anchor = parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : "";
        if (path.StartsWith('/') || path.IndexOfAny([':', '?', '*', '"', '<', '>', '|']) >= 0 ||
            !WorkspacePath.IsMarkdown(path) || anchor.Length > 256 || anchor.Any(char.IsControl))
        {
            throw InvalidMarkdownLiteral();
        }

        var explicitlyRelative = path.Split('/').Any(segment => segment is "." or "..");
        var rootPath = explicitlyRelative ? null : NormalizeMarkdownLiteral(path) ?? throw InvalidMarkdownLiteral();
        var sourceDirectory = sourcePath[..(sourcePath.LastIndexOf('/') + 1)];
        var localPath = NormalizeMarkdownLiteral(sourceDirectory + path);
        if (localPath == null && rootPath == null)
        {
            throw InvalidMarkdownLiteral();
        }
        var catalog = workspace.Catalog.Cards.Select(card => card.Path);
        var selected = localPath == null ? null : FindExact(localPath);
        if (selected == null && rootPath != null)
        {
            if (rootPath != localPath)
            {
                selected = FindExact(rootPath);
            }
            if (selected == null && workspace.InventoryReady)
            {
                // The workspace may itself be a subfolder of the repository named in the text.
                var root = model.Files.Root(workspaceId).Replace('\\', '/').TrimEnd('/');
                var suffix = "/" + rootPath;
                selected = UniqueAvailable(catalog.Where(candidate =>
                    (root + "/" + candidate).EndsWith(suffix, StringComparison.OrdinalIgnoreCase)));
            }
        }
        if (selected == null)
        {
            throw new WorkspaceException("missing-document", "No Markdown document was found for this path in the opened folder.");
        }
        return new ResolvedLink(LinkKind.Document, selected, anchor);

        // A case-sensitive directory can contain names that differ only by case. Prefer the literal spelling.
        string? FindExact(string expected)
        {
            if (catalog.Contains(expected, StringComparer.Ordinal) && Available(expected))
            {
                return expected;
            }
            return UniqueAvailable(catalog.Where(candidate => candidate.Equals(expected, StringComparison.OrdinalIgnoreCase)));
        }

        // Check only matching catalog entries through the native grant, including link, depth and size checks.
        bool Available(string candidate) => model.Files.FindInitialDocument(workspaceId, candidate) != null;

        // Stop once two live files match rather than guessing from their display order.
        string? UniqueAvailable(IEnumerable<string> candidates)
        {
            var matches = candidates.Where(Available).Take(2).ToArray();
            if (matches.Length > 1)
            {
                throw new WorkspaceException("ambiguous-document", "This Markdown path matches more than one document in the opened folder.");
            }
            return matches.FirstOrDefault();
        }
    }

    /// <summary>Applies the same logical workspace containment and excluded-folder rules used for Markdown links.</summary>
    private static string? NormalizeMarkdownLiteral(string path)
    {
        try
        {
            var normalized = WorkspacePath.Normalize(path);
            return WorkspacePath.IsIgnored(normalized) ? null : normalized;
        }
        catch (Exception error) when (error is WorkspaceException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Describes a malformed or out-of-grant inline file reference consistently.</summary>
    private static WorkspaceException InvalidMarkdownLiteral() =>
        new("invalid-path", "This Markdown path is invalid or outside the opened folder.");

    /// <summary>Keeps a successful selection usable when recording its recent location fails.</summary>
    internal async Task RememberOpenedLocationAsync(string path, string kind, CancellationToken token)
    {
        try { await model.Recent.RememberAsync(path, kind, token); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            DesktopLog.Write("warning", "recent-locations.save-failed");
        }
    }

    /// <summary>Reveals the captured file or opens a terminal through the active workspace grant.</summary>
    internal void Reveal(DesktopWorkspace workspace, string path, bool terminal)
    {
        if (model.Workspace == workspace)
        {
            DesktopFileActions.OpenLocation(model.Files, workspace.Info.Id, path, terminal);
        }
    }

    /// <summary>Recycles the confirmed revision and removes it from the active catalog and AI references.</summary>
    internal async Task<bool> RecycleAsync(DesktopWorkspace workspace, string path,
        Func<bool, Task<bool>> confirm, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (model.Workspace != workspace)
        {
            return false;
        }
        var revision = DesktopRecycleBin.Revision(model.Files, workspace.Info.Id, path);
        var hasDraft = workspace.Catalog.TryGetSession(path)?.NeedsSave == true;
        if (!await confirm(hasDraft) || model.Workspace != workspace)
        {
            return false;
        }
        token.ThrowIfCancellationRequested();
        DesktopRecycleBin.Delete(model.Files, workspace.Info.Id, path, revision);
        workspace.Catalog.ForgetDeletedDocument(path);
        workspace.References.Remove(path);
        return true;
    }

    /// <summary>Gets one user-granted Markdown file through the Windows picker.</summary>
    public async Task<string?> PickDocumentAsync(IntPtr owner, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        foreach (var extension in new[] { ".md", ".markdown", ".mdown" })
        {
            picker.FileTypeFilter.Add(extension);
        }
        InitializeWithWindow.Initialize(picker, owner);
        var file = await picker.PickSingleFileAsync();
        token.ThrowIfCancellationRequested();
        return file?.Path;
    }

    /// <summary>Gets one user-granted folder through the Windows picker.</summary>
    public async Task<string?> PickFolderAsync(IntPtr owner, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, owner);
        var folder = await picker.PickSingleFolderAsync();
        token.ThrowIfCancellationRequested();
        return folder?.Path;
    }

    /// <summary>Uses a per-format picker and confirms the actual destination extension.</summary>
    private static async Task<string?> PickSaveAsync(IntPtr owner, string filename, string extension, string label, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(filename) };
        picker.FileTypeChoices.Add(T(label), new[] { extension });
        InitializeWithWindow.Initialize(picker, owner);
        var result = await picker.PickSaveFileAsync();
        token.ThrowIfCancellationRequested();
        if (result == null)
        {
            return null;
        }
        if (!result.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new WorkspaceException("invalid-export", "Choose a filename ending in " + extension + ".");
        }
        return result.Path;
    }

    /// <summary>Saves the captured draft as a copy without allowing replacement of its original.</summary>
    public async Task<bool> SaveCopyAsync(IntPtr owner, CancellationToken token)
    {
        if (model.Workspace is not { Document: { } document } workspace)
        {
            return false;
        }
        if (Encoding.UTF8.GetByteCount(document.Source) > Limits.DocumentBytes)
        {
            throw new WorkspaceException("invalid-export", "The Markdown copy exceeds its size limit.");
        }
        await _exports.WaitAsync(token);
        try
        {
            var filename = Path.GetFileNameWithoutExtension(document.Path) + " - edited.md";
            var destination = await PickSaveAsync(owner, filename, ".md", "Markdown documents", token);
            if (destination == null)
            {
                return false;
            }
            using var original = ProtectMarkdownOriginal(workspace.Info.Id, document.Path, destination);
            await AtomicFile.WriteTextAsync(destination, document.Source, token);
            model.MarkExported(workspace, document.Path, document.Source);
            return true;
        }
        finally
        {
            _exports.Release();
        }
    }

    /// <summary>Writes the renderer's source-backed export to an explicitly selected destination.</summary>
    public async Task<object> SaveExportAsync(IntPtr owner, string format, string filename, string html,
        Func<string, string, CancellationToken, Task> printPdf, CancellationToken token)
    {
        if (format is not ("pdf" or "html") || Path.GetFileName(filename) != filename ||
            filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !filename.EndsWith("." + format, StringComparison.Ordinal))
        {
            throw new WorkspaceException("invalid-export", "The export filename is invalid.");
        }
        ValidateHtml(html);
        await _exports.WaitAsync(token);
        try
        {
            string? destination;
            if (options.SmokeTest)
            {
                Directory.CreateDirectory(options.ExportDirectory!);
                destination = Path.Combine(options.ExportDirectory!, filename);
            }
            else
            {
                destination = await PickSaveAsync(owner, filename, "." + format, format == "pdf" ? "PDF document" : "HTML document", token);
            }
            if (destination == null)
            {
                return new { filename, saved = false, cancelled = true };
            }
            if (format == "pdf")
            {
                await printPdf(html, destination, token);
            }
            else
            {
                await AtomicFile.WriteTextAsync(destination, html, token);
            }
            return new { filename, saved = true, cancelled = false };
        }
        finally
        {
            _exports.Release();
        }
    }

    /// <summary>Opens the self-contained document in the user's default external browser.</summary>
    public async Task<object> OpenPreviewAsync(string html, CancellationToken token)
    {
        ValidateHtml(html);
        var cache = Path.Combine(options.DataDirectory, "Previews");
        Directory.CreateDirectory(cache);
        var destination = Path.Combine(cache, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(html))) + ".html");
        await AtomicFile.WriteTextAsync(destination, html, token);
        token.ThrowIfCancellationRequested();
        Process.Start(new ProcessStartInfo(destination) { UseShellExecute = true });
        return new { opened = true };
    }

    /// <summary>Bounds the trusted renderer's standalone HTML before disk or print work.</summary>
    private static void ValidateHtml(string html)
    {
        if (Encoding.UTF8.GetByteCount(html) > 32 * 1048576 || !html.StartsWith("<!DOCTYPE html>", StringComparison.OrdinalIgnoreCase))
        {
            throw new WorkspaceException("invalid-export", "The browser preview exceeds its document limit.");
        }
    }

    /// <summary>Resolves the local Markdown source before applying the shared original-file guard.</summary>
    private SafeFileHandle? ProtectMarkdownOriginal(string workspaceId, string path, string destination)
    {
        if (!workspaceId.StartsWith("native:", StringComparison.Ordinal))
        {
            return null;
        }

        var relativePath = WorkspacePath.Normalize(path, imported: true).Replace('/', Path.DirectorySeparatorChar);
        var originalPath = Path.GetFullPath(Path.Combine(model.Files.Root(workspaceId), relativePath));
        return ProtectOriginal(originalPath, destination, "markdown-copy",
            "Choose a new filename for the edited copy, outside the opened Markdown files.");
    }

    /// <summary>Rejects original-path aliases and keeps an existing original guarded until the independent copy has committed.</summary>
    internal static SafeFileHandle? ProtectOriginal(string originalPath, string destination, string errorCode, string errorMessage)
    {
        destination = Path.GetFullPath(destination);
        if (string.Equals(originalPath, destination, StringComparison.OrdinalIgnoreCase))
        {
            throw new WorkspaceException(errorCode, errorMessage);
        }

        // Metadata-only access follows junctions without requiring content access. Excluding delete sharing
        // also prevents a destination alias from replacing the original between validation and atomic rename.
        var original = OpenFileMetadata(originalPath, 0, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        if (original.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            original.Dispose();
            if (error is 2 or 3)
            {
                // A missing original still must not be recreated via an alias of its parent directory.
                if (SameDestinationDirectory(originalPath, destination))
                {
                    throw new WorkspaceException(errorCode, errorMessage);
                }
                return null;
            }
            throw new Win32Exception(error);
        }

        try
        {
            if (File.Exists(destination))
            {
                using var target = OpenFileMetadata(destination, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
                if (target.IsInvalid)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                if (string.Equals(FinalFilePath(original), FinalFilePath(target), StringComparison.OrdinalIgnoreCase))
                {
                    throw new WorkspaceException(errorCode, errorMessage);
                }
            }
            return original;
        }
        catch
        {
            original.Dispose();
            throw;
        }
    }

    /// <summary>Detects the original filename through a directory alias when the original file does not yet exist.</summary>
    private static bool SameDestinationDirectory(string original, string destination)
    {
        if (!Path.GetFileName(original).Equals(Path.GetFileName(destination), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        const uint openDirectory = 0x02000000;
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        using var source = OpenFileMetadata(Path.GetDirectoryName(original)!, 0, share, IntPtr.Zero, FileMode.Open, openDirectory, IntPtr.Zero);
        using var target = OpenFileMetadata(Path.GetDirectoryName(destination)!, 0, share, IntPtr.Zero, FileMode.Open, openDirectory, IntPtr.Zero);
        return !source.IsInvalid && !target.IsInvalid &&
            string.Equals(FinalFilePath(source), FinalFilePath(target), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Obtains the normalized Windows path behind an opened file, resolving directory junctions and short-name aliases.</summary>
    private static string FinalFilePath(SafeFileHandle handle)
    {
        var path = new StringBuilder(512);
        var length = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, 0);
        if (length >= path.Capacity)
        {
            path.Capacity = checked((int)length + 1);
            length = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, 0);
        }
        if (length == 0 || length >= path.Capacity)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        return path.ToString();
    }

    /// <summary>Opens a metadata handle with explicit sharing while leaving file content unchanged.</summary>
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle OpenFileMetadata(string filename, uint access, FileShare share, IntPtr security,
        FileMode creation, uint flags, IntPtr template);

    /// <summary>Reads the normalized final path for a metadata handle using the Windows file API.</summary>
    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint capacity, uint flags);
}
