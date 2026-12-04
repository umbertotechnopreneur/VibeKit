/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; route trusted document renderer commands through desktop services; 2026-12-04
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.Text.Json;
using MarkVibe.Core;

namespace MarkVibe.Windows;

/// <summary>Routes authenticated renderer operations within the current workspace and export capabilities.</summary>
internal sealed class DocumentRendererRequests(DesktopOptions options, DesktopWorkspaceModel workspace, DesktopDocumentFiles files)
{
    /// <summary>Reads local images or routes a main reader's explicit exports through the native file boundary.</summary>
    internal async Task<object?> HandleAsync(string operation, JsonElement arguments, Func<nint> pickerOwner,
        Func<string, string, CancellationToken, Task>? printPdf, CancellationToken token)
    {
        return operation switch
        {
            "workspace.read" => await workspace.ReadImageAsync(Text(arguments, "workspaceId"), Text(arguments, "path"), token),
            "export.save" when printPdf != null => await files.SaveExportAsync(pickerOwner(), Text(arguments, "format"),
                Text(arguments, "filename"), Text(arguments, "html"), printPdf, token),
            "file.browser" when printPdf != null && !options.SmokeTest => await files.OpenPreviewAsync(Text(arguments, "html"), token),
            _ => throw new WorkspaceException("unknown-action", "This renderer operation is unavailable.")
        };
    }

    /// <summary>Reads string arguments without coercing malformed JSON values.</summary>
    private static string Text(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() ?? "" : "";
}
