/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; material choices for the Markdown reader
 * Human guidance: offer ten paper textures with native samples
 * Modified with AI: OpenAI Codex; default to the plain theme background for Focus; 2026-12-03
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
namespace MarkVibe.Core;

/// <summary>Identifies a bundled pair of light and dark paper tiles and its localizable name.</summary>
public sealed record ReaderPaper(string Id, string Label)
{
    public const string ThemeBackground = "none";
    public const string Default = ThemeBackground;
    public static IReadOnlyList<ReaderPaper> Options { get; } = Array.AsReadOnly<ReaderPaper>(
    [
        new("ivory", "Ivory"), new("antique", "Antique paper"), new("cotton", "Cotton rag"),
        new("vellum", "Vellum"), new("recycled", "Recycled pulp"), new("kraft", "Kraft"),
        new("washi", "Washi"), new("watercolor", "Watercolor paper"), new("newsprint", "Newsprint"), new("blue", "Blue paper")
    ]);

    /// <summary>Returns the selected texture or the plain theme background.</summary>
    public static string Normalize(string? id) => Options.FirstOrDefault(option => option.Id == id)?.Id ?? Default;
}
