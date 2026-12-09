/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared shell layout model; 2026-10-25
 * Human guidance: Umberto Giacobbi; keep models and services separate from the UI
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
namespace MarkVibe.Core;

/// <summary>Stores shell geometry and the reading column width. Defaults keep the assistant closed.</summary>
public sealed record ShellLayout(
    bool AiOpen = false,
    double AiWidth = 360,
    double SourceRatio = 0.5,
    double MapInspectorWidth = 290,
    bool ReaderExpanded = false,
    bool ReaderLarge = false)
{
    /// <summary>Bounds panel sizes and gives X-Large precedence if both reader widths were set.</summary>
    public ShellLayout Validated() => this with
    {
        AiWidth = double.IsFinite(AiWidth) ? Math.Clamp(AiWidth, 300, 600) : 360,
        SourceRatio = double.IsFinite(SourceRatio) ? Math.Clamp(SourceRatio, 0.2, 0.8) : 0.5,
        MapInspectorWidth = double.IsFinite(MapInspectorWidth) ? Math.Clamp(MapInspectorWidth, 220, 600) : 290,
        ReaderLarge = ReaderLarge && !ReaderExpanded
    };
}
