// SPDX-License-Identifier: MIT
/* VBWR B
 *
 * Project: HelpMe
 * Repository: https://github.com/umbertotechnopreneur/PromptMeUp
 * Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
 *
 * VibeWare: Human intent, AI execution, and plenty of tokens
 * Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT - see LICENSE
 *
 * VBWR E */

using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Reserves the Home header and status area around the first-run dialog.</summary>
internal sealed class FirstRunOverlayPainter(IAnsiConsole console, ILocalizationService text, IConsoleShellView shell)
{
    private readonly TerminalOverlayPainter _overlay = new(console, frame => HomeView.CreateBackdrop(text, shell.Options, frame),
        maxWidth: 86, maxHeight: 22, topInset: HeaderHeight,
        bottomInset: frame => frame.Height >= 28 ? FullscreenFooter.Height() : 4,
        backdropVersion: () => text.Language);

    internal int ContentHeight => _overlay.ContentHeight;
    internal int ContentWidth => _overlay.ContentWidth;

    /// <summary>Paints the current setup step over the Home workspace.</summary>
    internal void Paint(IRenderable content, string title) => _overlay.Paint(content, title);

    /// <summary>Keeps the Home logo and navigation visible above the dialog.</summary>
    private static int HeaderHeight(FullscreenFrame frame) => frame.Height >= HomeView.BannerMinimumHeight
        ? FullscreenHeader.Height + WelcomeBanner.ArtworkHeight + 1
        : FullscreenHeader.Height;
}
