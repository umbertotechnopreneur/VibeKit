/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; common map document commands for native surfaces
 * Human guidance: reuse document actions while preserving each surface's behavior
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
namespace MarkVibe.Windows;

internal sealed partial class WindowsMapView
{
    /// <summary>Pairs a localized command key with the action for one document target.</summary>
    private readonly record struct MapDocumentCommand(string LabelKey, Action Execute);

    /// <summary>Opens the document in the main viewer and retains a link's destination anchor.</summary>
    private MapDocumentCommand OpenDocumentCommand(string path, string anchor = "") =>
        new("Open document", () => OpenDocument?.Invoke(path, anchor));

    /// <summary>Reads the document in the current preview and retains a link's destination anchor.</summary>
    private MapDocumentCommand ReadHereCommand(string path, string anchor = "") =>
        new("Read here", () => PreviewDocument?.Invoke(path, anchor));

    /// <summary>Centers the document in the map and updates its selection.</summary>
    private MapDocumentCommand FocusDocumentCommand(string path) =>
        new("Focus on this page", () => Select(path, true));

    /// <summary>Toggles the document's membership using the label for its current membership.</summary>
    private MapDocumentCommand ReferenceDocumentCommand(string path) =>
        new(ReferenceLabel(path), () => ToggleAiContext?.Invoke(path));

    /// <summary>Provides the same membership label for toolbar, inspector and card menu actions.</summary>
    private string ReferenceLabel(string path) => _referencePaths.Contains(path)
        ? "Remove from AI context"
        : "Add selected document to AI context";
}
