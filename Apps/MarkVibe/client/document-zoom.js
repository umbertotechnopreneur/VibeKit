/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; focus-aware reader and source zoom
 * Human guidance: keep zoom controls outside the document flow
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */

const minimumZoom = 25;
const maximumZoom = 400;
const minimumFitZoom = 1;
const steps = [25, 33, 50, 67, 80, 90, 100, 110, 125, 150, 175, 200, 250, 300, 400];

/** Keep zoom session state per mounted pane, including adaptive fit while that pane is visible. */
export class DocumentZoom {
  /** Observe each live pane and report zoom through the owning renderer. */
  constructor(activeHost, changed, preservePosition) {
    this.activeHost = activeHost;
    this.changed = changed;
    this.preservePosition = preservePosition;
    this.panes = new Map();
    this.bottomInset = 0;
    this.observer = new ResizeObserver(() => this.scheduleFit());
  }

  /** Track the document and its independently sized rendering panes after an accepted render. */
  attach(reader, source, defaultReaderPercent, reset) {
    this.suspend();
    const panes = this.panes;
    this.panes = new Map();
    for (const [view, host] of [["read", reader], ["source", source]]) {
      if (!host) {
        continue;
      }
      const previous = panes.get(view);
      const percent = view === "read" ? defaultReaderPercent : 100;
      const state = previous?.host === host && !reset
        ? previous
        : { host, view, mode: "manual", percent, usesPreference: view === "read" };
      if (state.usesPreference) {
        state.percent = percent;
      }
      this.panes.set(view, state);
      this.observer.observe(host.container);
      if (view === "read") {
        this.observer.observe(host.article);
      }
      this.fitOrApply(state);
    }
    this.published = undefined;
    this.publish();
  }

  /** Update a reader still following the saved scale when native appearance preferences change. */
  updateReaderDefault(percent) {
    const state = this.panes.get("read");
    if (state?.usesPreference && state.percent !== percent) {
      state.percent = percent;
      this.fitOrApply(state);
      this.publish();
    }
  }

  /** Reserve the measured toolbar clearance only in the pane that currently contains it. */
  setBottomInset(view, value, apply) {
    const inset = Number.isFinite(value) ? Math.max(0, Math.min(120, value)) : 0;
    if (inset === this.bottomInset && view === this.insetView) {
      return;
    }
    this.insetView = view;
    this.bottomInset = inset;
    if (apply) {
      for (const state of this.panes.values()) {
        this.fitOrApply(state);
      }
      this.publish();
    }
  }

  /** Read or change zoom for the focused visible pane or an explicitly named visible pane. */
  command({ action, view }) {
    const state = this.state(view);
    if (!state || action === "get") {
      return this.describe(state);
    }
    if (action === "fit-width" || action === "fit-height") {
      state.mode = action;
    } else {
      if (action === "in") {
        state.percent = steps.find(value => value > state.percent) ?? maximumZoom;
      } else if (action === "out") {
        state.percent = steps.findLast(value => value < state.percent) ?? state.percent;
      } else if (action === "reset") {
        state.percent = 100;
      } else {
        return this.describe(state);
      }
      state.mode = "manual";
    }
    state.usesPreference = false;
    this.fitOrApply(state);
    this.publish();
    return this.describe(state);
  }

  /** Report the focused pane's effective zoom and supported actions after deduplicating state changes. */
  publish() {
    const zoom = this.describe(this.state());
    const signature = JSON.stringify(zoom);
    if (signature !== this.published) {
      this.published = signature;
      this.changed(zoom);
    }
  }

  /** Stop fitting while a new rendering snapshot is replacing the current pane content. */
  suspend() {
    this.observer.disconnect();
    cancelAnimationFrame(this.frame);
    this.frame = undefined;
  }

  /** Release the old pane state when the native viewer clears its document. */
  clear() {
    this.suspend();
    this.panes.clear();
    this.published = undefined;
  }

  /** Resolve the visible host selected by the owning reader. */
  state(view) {
    const host = this.activeHost(view);
    return [...this.panes.values()].find(state => state.host === host && (!view || state.view === view));
  }

  /** Produce the renderer bridge's stable state shape. */
  describe(state) {
    const percent = state?.percent ?? 100;
    return {
      percent, mode: state?.mode ?? "manual", view: state?.view ?? "read",
      canZoomIn: !!state && percent < maximumZoom,
      canZoomOut: !!state && percent > minimumZoom,
      canFitWidth: !!state,
      canFitHeight: !!state
    };
  }

  /** Refit after the actual pane or document extent changes, coalescing observer callbacks. */
  scheduleFit() {
    if (this.frame !== undefined || ![...this.panes.values()].some(state => state.mode !== "manual")) {
      return;
    }
    this.frame = requestAnimationFrame(() => {
      this.frame = undefined;
      for (const state of this.panes.values()) {
        if (state.mode !== "manual") {
          this.fitOrApply(state);
        }
      }
      this.publish();
    });
  }

  /** Scale the current document while preserving its source-backed reading position. */
  fitOrApply(state) {
    const { host, view, mode } = state;
    if (!host.body.clientWidth || !host.body.clientHeight) {
      return;
    }
    this.preservePosition(host, () => {
      if (view === "source") {
        this.applySource(state);
      } else {
        this.applyReader(state);
      }
    });
  }

  /** Measure the real reader article at 100% before scaling its rendered width or height. */
  applyReader(state) {
    const { host, mode } = state;
    const { article, body, container } = host;
    const inset = this.viewportInset(state);
    container.style.setProperty("--viewer-zoom-inset", `${inset}px`);
    article.style.removeProperty("zoom");
    article.style.removeProperty("width");
    if (mode === "manual") {
      container.style.setProperty("--reading-scale", String(state.percent / 100));
      return;
    }
    container.style.setProperty("--reading-scale", "1");
    const width = article.getBoundingClientRect().width;
    const height = article.getBoundingClientRect().height;
    const viewport = mode === "fit-width" ? body.clientWidth : body.clientHeight - inset;
    const extent = mode === "fit-width" ? Math.max(width, article.scrollWidth) : Math.max(height, article.scrollHeight);
    state.percent = this.fitPercent(viewport, extent);
    article.style.width = `${width}px`;
    article.style.zoom = String(state.percent / 100);
  }

  /** Fit unwrapped source with Monaco's natural line geometry and independent axis measurements. */
  applySource(state) {
    const { host, mode } = state;
    const inset = this.viewportInset(state);
    if (mode === "manual") {
      host.setZoom(state.percent, true, inset);
      return;
    }
    const horizontal = mode === "fit-width";
    host.setZoom(100, false, 0);
    const viewport = horizontal ? host.body.clientWidth : host.body.clientHeight - inset;
    state.percent = this.fitPercent(viewport, host.zoomExtent(horizontal));
    host.setZoom(state.percent, false, inset);
  }

  /** Preserve an operable document area in very short preview windows. */
  viewportInset({ view, host }) {
    return view === this.insetView ? Math.min(this.bottomInset, Math.max(0, host.body.clientHeight - 32)) : 0;
  }

  /** Calculate a bounded percentage from measured viewport and document dimensions. */
  fitPercent(viewport, extent) {
    return extent > 0
      ? Math.min(maximumZoom, Math.max(minimumFitZoom, Math.floor(100 * viewport / extent)))
      : 100;
  }
}
