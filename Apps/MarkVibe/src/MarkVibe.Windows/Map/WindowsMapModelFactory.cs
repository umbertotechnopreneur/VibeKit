/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; construct map state with workspace-scoped dependencies; 2026-12-04
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;

namespace MarkVibe.Windows;

/// <summary>Combines the injected file boundary with a catalog selected when a workspace is displayed.</summary>
internal sealed class WindowsMapModelFactory(DesktopWorkspaceModel model)
{
    /// <summary>Creates isolated graph state for the selected workspace and catalog.</summary>
    internal WindowsMapModel Create(WorkspaceInfo workspace, DocumentCatalog catalog) => new(model.Files, workspace, catalog);
}
