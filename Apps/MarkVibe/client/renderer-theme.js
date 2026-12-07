/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; project the native appearance resources into the embedded renderer; 2026-12-04
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */

export const rendererTheme = globalThis.markvibeDesktop?.theme;

const colors = {
  paper: "--panel",
  text: "--text",
  muted: "--muted",
  line: "--line",
  accent: "--accent",
  accentSoft: "--accent-soft",
  code: "--code",
  glassOutline: "--mv-glass-outline",
  glassHoverOutline: "--mv-glass-hover-outline"
};

/** Quotes a trusted local font family while keeping the original renderer fallback stack. */
function fontStack(family, fallback) {
  return family ? `${JSON.stringify(family)}, ${fallback}` : undefined;
}

/** Converts one native DIP typography value to the equivalent CSS pixel size. */
function pixelSize(value) {
  return Number.isFinite(value) ? `${value}px` : undefined;
}

/** Projects the native palette, font families and sizes as inherited CSS properties. */
function variables(mode, printing = false) {
  const palette = rendererTheme?.[mode];
  const printCode = printing ? rendererTheme?.printCode : undefined;
  const result = Object.entries(colors).map(([property, name]) => [
    name, property === "code" && printCode ? printCode : palette?.[property]
  ]);
  result.push(
    ["--mv-font", fontStack(rendererTheme?.fontFamily, "system-ui,-apple-system,BlinkMacSystemFont,sans-serif")],
    ["--mv-mono-font", rendererTheme?.monoFontFamily ? JSON.stringify(rendererTheme.monoFontFamily) : undefined],
    ["--mv-code-font", fontStack(rendererTheme?.codeFontFamily, '"SFMono-Regular",Consolas,"Liberation Mono",monospace')],
    ["--mv-meta-size", pixelSize(rendererTheme?.metaSize)],
    ["--mv-control-size", pixelSize(rendererTheme?.controlSize)],
    ["--mv-body-size", pixelSize(rendererTheme?.bodySize)]
  );
  return result.filter(([, value]) => value != null);
}

/** Applies native resources at the document root so both renderer shadow trees inherit them. */
export function applyRendererTheme(root, mode) {
  for (const [name, value] of variables(mode)) {
    root.style.setProperty(name, value);
  }
}

/** Inlines the normal light paper defaults so standalone exports need no desktop bridge. */
export function printThemeCss() {
  const declarations = variables("light", true).map(([name, value]) => `${name}:${value};`).join("");
  return declarations ? `html{${declarations}}\n` : "";
}
