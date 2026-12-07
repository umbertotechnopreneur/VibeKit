// SPDX-License-Identifier: MIT
namespace VibeWare.Vignette;

/// <summary>Supplies an isolated identity when compiling Vignette models without the Windows UI.</summary>
internal static class App
{
    /// <summary>Keeps any model-check storage separate from the installed application.</summary>
    internal const string AppId = "VignettePipelineChecks";
}
