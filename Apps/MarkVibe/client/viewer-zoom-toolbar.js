/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; composited zoom controls for rendered documents
 * Human guidance: float a frosted zoom bar directly above each viewer's content
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */

import { localize, refreshTranslations, t } from "./i18n.js";

const readerWidthLabels = { standard: "Standard", large: "Large", "x-large": "X-Large" };

/** Builds the accessible, unscaled control surface shared by live documents and diagrams. */
export class ViewerZoomToolbar {
  /** Route zoom and optional reader actions; document IDs remain unique among embedded diagrams. */
  constructor(command, documentControls = false, readerCommand) {
    const bar = document.createElement("div");
    this.element = bar;
    bar.className = "mv-viewport-glass mv-zoom-toolbar " + (documentControls ? "mv-document-zoom" : "mv-diagram-zoom");
    bar.dataset.mvViewerControl = "";
    bar.setAttribute("role", "group");
    localize(bar, "Viewer zoom", "aria-label");
    this.buttons = new Map();

    /** Keep icons decorative and expose localized names through each native HTML button. */
    const addButton = (group, action, label, id, path, activate = command) => {
      const button = document.createElement("button");
      button.type = "button";
      button.className = "mv-zoom-action";
      if (documentControls) button.id = id;
      localize(button, label, "aria-label");
      localize(button, label, "title");
      const icon = document.createElementNS("http://www.w3.org/2000/svg", "svg");
      icon.setAttribute("viewBox", "0 0 20 20");
      icon.setAttribute("aria-hidden", "true");
      const lines = document.createElementNS(icon.namespaceURI, "path");
      lines.setAttribute("d", path);
      icon.append(lines);
      button.append(icon);
      button.addEventListener("click", () => activate(action));
      this.buttons.set(action, button);
      group.append(button);
      return button;
    };
    const scale = document.createElement("div");
    scale.className = "mv-zoom-group";
    const fit = document.createElement("div");
    fit.className = "mv-zoom-group mv-zoom-fit";
    bar.append(scale, fit);

    addButton(scale, "out", "Zoom out", "ZoomOutButton", "M4 10h12");
    this.level = document.createElement("output");
    this.level.className = "mv-zoom-level";
    if (documentControls) this.level.id = "ZoomPercentage";
    localize(this.level, "Zoom level", "aria-label");
    scale.append(this.level);
    addButton(scale, "in", "Zoom in", "ZoomInButton", "M4 10h12M10 4v12");
    addButton(fit, "fit-width", "Fit width", "FitHorizontalButton", "M2 4v12m16-12v12M5 10h10M8 7l-3 3 3 3m4-6 3 3-3 3");
    addButton(fit, "fit-height", "Fit height", "FitVerticalButton", "M4 2h12M4 18h12M10 5v10M7 8l3-3 3 3m-6 4 3 3 3-3");

    if (readerCommand) {
      const appearance = document.createElement("div");
      const files = document.createElement("div");
      appearance.className = "mv-zoom-group mv-reader-action-group";
      files.className = "mv-zoom-group mv-reader-action-group";
      this.widthButton = addButton(appearance, "cycleColumnWidth", "Column width", "ReaderWidthButton",
        "M2 4h16v12H2zM6 4v12m8-12v12", readerCommand);
      this.widthButton.classList.add("mv-reader-width-action");
      this.widthLabel = document.createElement("span");
      this.widthButton.append(this.widthLabel);
      addButton(appearance, "paper", "Paper", "ReaderPaperButton",
        "M5 3h7l3 3v11H5zM12 3v3h3M7.5 10h5M7.5 13h5", readerCommand);
      addButton(appearance, "appearance", "Reader appearance", "ReaderAppearanceButton",
        "M3 5h14M3 10h14M3 15h14M7 3v4M13 8v4M8 13v4", readerCommand);
      addButton(files, "copyPath", "Copy file path", "ReaderCopyPathButton",
        "M8 6H6a4 4 0 0 0 0 8h2m4-8h2a4 4 0 0 1 0 8h-2M7 10h6", readerCommand);
      const reveal = addButton(files, "reveal", "Show in File Explorer", "ReaderRevealButton",
        "M2.5 5.5h6l2 2h7v8h-15z", readerCommand);
      const terminal = addButton(files, "terminal", "Open in terminal", "ReaderTerminalButton",
        "M2.5 4h15v12h-15zM6 8l2 2-2 2m4 1h4", readerCommand);
      reveal.classList.add("mv-reader-local-action");
      terminal.classList.add("mv-reader-local-action");
      this.readerGroups = [appearance, files];
      this.localFileActions = [reveal, terminal];
      this.setReaderActions(null);
      bar.append(appearance, files);
    }
  }

  /** Show the active column width on the button that cycles the reader presets. */
  setReaderWidth(width) {
    const label = readerWidthLabels[width];
    localize(this.widthLabel, label);
    localize(this.widthButton, "Column width: {0}", "aria-label", t(label));
    localize(this.widthButton, "Column width: {0}", "title", t(label));
  }

  /** Show native commands only when the toolbar belongs to the main reader. */
  setReaderActions(options) {
    for (const group of this.readerGroups ?? []) {
      group.toggleAttribute("hidden", !options);
    }
    for (const action of this.localFileActions ?? []) {
      action.toggleAttribute("hidden", !options?.localFiles);
    }
  }

  /** Refresh the displayed scale, available steps and the selected fit axis from the owner's state. */
  update({ percent, canZoomIn, canZoomOut, canFitWidth, canFitHeight, mode }) {
    const language = document.documentElement.lang;
    if (this.language !== language) {
      this.language = language;
      refreshTranslations(this.element);
      this.format = new Intl.NumberFormat(language || undefined, { style: "percent", maximumFractionDigits: 1 });
    }
    const level = this.format.format(percent / 100);
    if (this.level.value !== level) this.level.value = level;
    this.buttons.get("in").disabled = !canZoomIn;
    this.buttons.get("out").disabled = !canZoomOut;
    this.buttons.get("fit-width").disabled = !canFitWidth;
    this.buttons.get("fit-height").disabled = !canFitHeight;
    this.buttons.get("fit-width").setAttribute("aria-pressed", String(mode === "fit-width"));
    this.buttons.get("fit-height").setAttribute("aria-pressed", String(mode === "fit-height"));
  }
}
