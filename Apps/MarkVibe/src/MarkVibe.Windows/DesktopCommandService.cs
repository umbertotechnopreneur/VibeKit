/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; workspace-scoped desktop command routing; 2026-12-04
 * Human guidance: centralize desktop commands and keep platform presentation in the window
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;

namespace MarkVibe.Windows;

/// <summary>Resolves menu eligibility and routes captured document commands for one window.</summary>
internal sealed class DesktopCommandService(DesktopWorkspaceModel model, DesktopDocumentFiles files)
{
    /// <summary>Describes applicable commands and additional menu sections for the captured workspace.</summary>
    internal sealed record FileMenu(DesktopWorkspace Workspace, IReadOnlyList<DocumentMenuItem> Items,
        bool HasSourceContext, bool ShowReaderOptions, bool ShowAddToAiContext);

    /// <summary>Captures the workspace, document context and existing action identifier at menu invocation.</summary>
    internal readonly record struct FileRequest(DesktopWorkspace Workspace, FileMenuTarget Target, string Action, bool LocalFiles);

    /// <summary>Provides the window's presentation and operating-system effects for a validated request.</summary>
    internal readonly record struct FileHandlers(
        Action<string> CopyText,
        Func<DesktopWorkspace, MarkdownModel, string, CancellationToken, Task> Export,
        Func<DesktopWorkspace, string, CancellationToken, Task> DeleteDocument,
        Func<string, CancellationToken, Task> ChangeView,
        Action<FileMenuTarget> ShowFind,
        Func<CancellationToken, Task> RefreshAppearance,
        Func<ReadingPosition, CancellationToken, Task> RestoreSourcePosition);

    /// <summary>Returns the applicable file commands and their UI sections for the active workspace.</summary>
    internal FileMenu? DescribeFileMenu(FileMenuTarget target, bool localFiles, bool includeReaderActions)
    {
        if (model.Workspace is not { } workspace || workspace.Info.Id != target.WorkspaceId)
        {
            return null;
        }

        var hasContext = includeReaderActions || target.Fingerprint.Length > 0 || target.HeadingId.Length > 0;
        var document = hasContext && workspace.Document?.Path == target.Path ? workspace.Document : null;
        var commands = DocumentCommands.Create(target, localFiles, document, model.Layout.ReaderExpanded, model.Layout.ReaderLarge);
        return new(workspace, commands, HasSourceContext: document != null,
            ShowReaderOptions: includeReaderActions || document != null,
            ShowAddToAiContext: !target.IsFolder && WorkspacePath.IsMarkdown(target.Path) && target.Path != workspace.Document?.Path);
    }

    /// <summary>Checks the captured context and dispatches only the existing document and file actions.</summary>
    internal async Task ExecuteFileAsync(FileRequest request, FileHandlers handlers, CancellationToken token)
    {
        var (workspace, target, action, localFiles) = request;
        if (model.Workspace != workspace)
        {
            return;
        }

        var document = workspace.Document;
        var current = document?.Path == target.Path && (target.Fingerprint.Length == 0 || document.Fingerprint == target.Fingerprint)
            ? document : null;
        if (target.Fingerprint.Length > 0 && current == null)
        {
            return;
        }

        switch (action)
        {
            case "copySelection":
                handlers.CopyText(target.SelectedText);
                break;
            case "copyPath":
                handlers.CopyText(model.Files.ResolveLocation(workspace.Info.Id, target.Path));
                break;
            case "copyFile":
                var content = current ?? await model.ReadAsync(target.Path, token);
                if (model.Workspace == workspace)
                {
                    handlers.CopyText(content.Source);
                }
                break;
            case "copySection" when current != null:
                handlers.CopyText(DocumentContentService.CopySectionLink(current, target));
                break;
            case "copyTableTsv" when current != null:
                handlers.CopyText(DocumentContentService.CopyTableTsv(current, target));
                break;
            case "copyTableMarkdown" when current != null:
                handlers.CopyText(DocumentContentService.CopyTableMarkdown(current, target));
                break;
            case "copyCode" when current != null:
                handlers.CopyText(DocumentContentService.CopyCode(current, target));
                break;
            case "browser":
                var selected = current ?? await model.ReadAsync(target.Path, token);
                if (model.Workspace == workspace)
                {
                    await handlers.Export(workspace, selected, "browser", token);
                }
                break;
            case "reveal":
            case "terminal":
                files.Reveal(workspace, target.Path, action == "terminal");
                break;
            case "delete" when !target.IsFolder && localFiles:
                await handlers.DeleteDocument(workspace, target.Path, token);
                break;
            case "find":
                if (model.View == "map")
                {
                    await handlers.ChangeView("read", token);
                }
                if (model.Workspace == workspace)
                {
                    handlers.ShowFind(target);
                }
                break;
            case "column":
            case "largeColumn":
            case "expandedColumn":
            case "cycleColumnWidth":
                // Setting the model before the save yields lets successive presses advance the latest width.
                var layout = model.Layout;
                var widthAction = (action, layout.ReaderExpanded, layout.ReaderLarge) switch
                {
                    ("cycleColumnWidth", true, _) => "column",
                    ("cycleColumnWidth", false, true) => "expandedColumn",
                    ("cycleColumnWidth", false, false) => "largeColumn",
                    _ => action
                };
                var saveLayout = model.SetLayoutAsync(layout with
                {
                    ReaderExpanded = widthAction == "expandedColumn",
                    ReaderLarge = widthAction == "largeColumn"
                }, token);
                await Task.WhenAll(saveLayout, handlers.RefreshAppearance(token));
                break;
            case "sourceHere" when current != null:
                var sourceLine = DocumentContentService.Describe(current, target).SourceLine;
                if (sourceLine > 0)
                {
                    await handlers.ChangeView("source", token);
                    var position = new ReadingPosition(SourceLine: sourceLine);
                    await handlers.RestoreSourcePosition(position, token);
                    model.CapturePosition(target.WorkspaceId, target.Path, position);
                }
                break;
            case "exportPdf" when current != null:
                await handlers.Export(workspace, current, "pdf", token);
                break;
            case "exportHtml" when current != null:
                await handlers.Export(workspace, current, "html", token);
                break;
        }
    }
}
