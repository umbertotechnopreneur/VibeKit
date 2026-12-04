/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; window-scoped WebView2 runtime and bundled assets; 2026-12-04
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.IO;
using MarkVibe.Core;
using Microsoft.Web.WebView2.Core;

namespace MarkVibe.Windows;

/// <summary>Owns the window's shared WebView2 profile and known local renderer assets.</summary>
internal sealed class DocumentRendererEnvironment(DesktopOptions options)
{
    private Task<CoreWebView2Environment>? _startup;

    /// <summary>Provides the trusted folder mapped to the document renderer origin.</summary>
    internal string AssetsDirectory => options.AssetsDirectory;

    /// <summary>Allows developer tools only for the existing isolated diagnostics mode.</summary>
    internal bool EnableDevTools => options.SmokeTest;

    /// <summary>Overlaps the first WebView startup with opening a document on the owning UI thread.</summary>
    internal async Task PrewarmAsync()
    {
        if (_startup != null)
        {
            return;
        }
        try
        {
            await GetAsync();
        }
        catch (Exception error)
        {
            DesktopLog.Error("document.environment-startup", error);
        }
    }

    /// <summary>Shares initialization across controllers and allows a later controller to retry a failed startup.</summary>
    internal Task<CoreWebView2Environment> GetAsync()
    {
        if (_startup == null || _startup.IsFaulted || _startup.IsCanceled)
        {
            _startup = CreateAsync();
        }
        return _startup;
    }

    /// <summary>Rejects missing renderer assets before a visible controller starts.</summary>
    internal void RequireEntryPage()
    {
        if (!File.Exists(Path.Combine(AssetsDirectory, "index.html")))
        {
            throw new IOException("The bundled document renderer is missing. Rebuild MarkVibe.");
        }
    }

    /// <summary>Resolves only a paper tile from the maintained catalog into the trusted asset directory.</summary>
    internal string? PaperTilePath(string paper, bool dark) => ReaderPaper.Options.Any(option => option.Id == paper)
        ? Path.Combine(AssetsDirectory, "images", $"paper-{paper}-{(dark ? "dark" : "light")}.png")
        : null;

    /// <summary>Creates the private profile with the original opt-in diagnostics on the owning UI thread.</summary>
    private async Task<CoreWebView2Environment> CreateAsync()
    {
        var arguments = "--no-first-run";
        if (options.DebugPort != 0)
        {
            arguments += " --remote-debugging-address=127.0.0.1 --remote-debugging-port=" + options.DebugPort;
        }
        var userData = Path.Combine(options.DataDirectory, "WebView2.WinUI");
        return await CoreWebView2Environment.CreateWithOptionsAsync(null, userData,
            new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = arguments });
    }
}
