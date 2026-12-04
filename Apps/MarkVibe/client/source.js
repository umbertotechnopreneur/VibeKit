/* VBWR B
 *
 * Project: MarkVibe
 * Repository: https://github.com/umbertotechnopreneur/MarkVibe
 * Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
 *
 * VibeWare: Human intent, AI execution, and plenty of tokens
 * Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
 *
 * Modified with AI: OpenAI Codex; readability revision; 2026-10-11
 * Human guidance: Umberto Giacobbi; repository readability rules and MIT licensing
 * Modified with AI: OpenAI Codex; source fingerprints and selection notifications; 2026-10-11
 * Human guidance: Umberto Giacobbi; stateless scoped edits and a one-minute deadline
 * Modified with AI: OpenAI Codex; source cache eviction and detached fallback cleanup; 2026-10-23
 * Human guidance: Umberto Giacobbi; reduce retained resources while preserving source behavior
 * Evidence: AI-DEVELOPMENT-DISCLOSURE.md; .github/tasks/archive.md
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT (see LICENSE)
 *
 * VBWR E */

import { createRoot, textElement, uiText } from "./markdown.js";
import { t, localize } from "./i18n.js";
import { checkCancelled, nextFrame } from "./path.js";
import { attachFileContext, fileContextTarget, fileSelection } from "./file-context.js";
import { clearDocumentFind, findDocument } from "./document-find.js";
import { rendererTheme } from "./renderer-theme.js";

const modelCache = new Map();
const fullTypography = { fontSize: rendererTheme?.sourceSize ?? 20, lineHeight: 29, topPadding: 32 };
const splitTypography = { fontSize: rendererTheme?.splitSourceSize ?? 17, lineHeight: 25, topPadding: 22 };
const bottomPadding = 20;
let monacoPromise;

/** Lazily load and retain the local Monaco adapter for source view hosts. */
function monaco() {
  return monacoPromise ??= import("./monaco-adapter.js").then(({ monaco: api }) => {
    if (rendererTheme?.light && rendererTheme?.dark) {
      defineSourceTheme(api, "markvibe-source-light", "vs", rendererTheme.light);
      defineSourceTheme(api, "markvibe-source-dark", "vs-dark", rendererTheme.dark);
    }
    return api;
  });
}

/** Keep structural Markdown punctuation quiet while making heading lines recognizable. */
function defineSourceTheme(api, name, base, palette) {
  const { paper: canvas, sourceText: text, sourceMuted: muted, sourceHeading: heading, sourceLink: link } = palette;
  const tokenColor = value => value.slice(1);
  api.editor.defineTheme(name, {
    base, inherit: true,
    colors: {
      "editor.background": canvas,
      "editor.foreground": text,
      "editorGutter.background": canvas,
      "editorLineNumber.foreground": muted,
      "editorLineNumber.activeForeground": muted
    },
    rules: [
      { token: "", foreground: tokenColor(text) },
      { token: "keyword.md", foreground: tokenColor(muted) },
      { token: "keyword.table.left.md", foreground: tokenColor(muted) },
      { token: "keyword.table.middle.md", foreground: tokenColor(muted) },
      { token: "keyword.table.right.md", foreground: tokenColor(muted) },
      { token: "keyword.table.header.md", foreground: tokenColor(text) },
      { token: "keyword.heading.md", foreground: tokenColor(heading), fontStyle: "bold" },
      { token: "variable.md", foreground: tokenColor(link) },
      { token: "string.link.md", foreground: tokenColor(link) }
    ]
  });
}

/** Dispose every retained Monaco model and clear the source model cache. */
export function disposeSourceModels() {
  for (const value of modelCache.values()) {
    value.model.dispose();
  }

  modelCache.clear();
}

/** Dispose cached source models associated with a released workspace. */
export function releaseSourceWorkspace(workspaceId) {
  for (const [modelCacheKey, value] of modelCache) {
    if (value.workspaceId === workspaceId) {
      value.model.dispose();
      modelCache.delete(modelCacheKey);
    }
  }
}

/** Retain a source model and evict older cached entries above the established limit. */
function remember(key, entry) {
  modelCache.delete(key);
  modelCache.set(key, entry);

  for (const [oldest, oldEntry] of modelCache) {
    if (modelCache.size <= 3) {
      break;
    }

    // Keep a model still used by a visible host, even when the cache is over its limit.
    if (oldEntry.users) {
      continue;
    }
    oldEntry.model.dispose();
    modelCache.delete(oldest);
  }
}

/** Own the read-only source view, cached editor state and DOM subscriptions. */
export class SourceHost {

  /** Mount source controls and register editor, fallback and resize lifecycle handlers. */
  constructor(element, id, emit) {
    Object.assign(this, createRoot(element, "source"));
    this.id = id;
    this.emit = emit;
    this.revision = 0;
    this.zoom = 1;
    this.wrap = true;
    this.zoomInset = 0;
    this.typography = splitTypography;
    this.contrast = matchMedia("(forced-colors: active)");
    this.contrastLifecycle = new AbortController();
    this.contrast.addEventListener("change", () => { void this.theme(); }, { signal: this.contrastLifecycle.signal });

    this.content = document.createElement("div");
    this.content.className = "source-content";
    localize(this.content, "Read-only Markdown source", "aria-label");
    this.body.append(this.content);

    /** Resolve the current document when its context gesture occurs, after any navigation. */
    this.disposeFileContext = attachFileContext(this.body, emit,
      (target, event) => fileContextTarget(this, target, event),
      () => fileSelection(this));

    this.resizeObserver = new ResizeObserver(() => this.resize());
    this.resizeObserver.observe(this.container);
  }

  /** Retain the current editor view state before disposing or replacing its active model. */
  saveEditor() {
    clearDocumentFind(this);
    if (this.editor && this.key && modelCache.has(this.key)) {
      const entry = modelCache.get(this.key);
      entry.state = this.editor.saveViewState();
      entry.users = 0;
    }

    this.editor?.dispose();
    this.editor = null;
    this.scrollSubscription?.dispose();
    this.scrollSubscription = null;
    this.selectionSubscription?.dispose();
    this.selectionSubscription = null;
    // Detached fallback rows can otherwise retain an entire previous document beside Monaco.
    this.textarea = null;
    this.lineElements = null;
    this.pane = null;
    this.sourceWidth = undefined;
    this.container.removeAttribute("data-explicit-source-theme");
  }

  /** Display read-only source with cached Monaco state or a usable plain-text fallback. */
  async render({ workspaceId, path, source, fingerprint, preferences, desktopMonaco = false }, signal) {
    const revision = ++this.revision;

    // A newly visible document surface can still have a zero width until layout.
    // That transient state must not force the mobile fallback on a desktop.
    for (let frame = 0; frame < 32 && this.container.clientWidth === 0; frame++) {
      await nextFrame();
      checkCancelled(signal);
      if (revision !== this.revision || !this.container.isConnected) {
        return;
      }
    }

    if (!this.container.clientWidth) {
      return;
    }

    const simple = preferences.simpleSource || (!desktopMonaco && (
      matchMedia("(pointer:coarse)").matches ||
      this.container.clientWidth < 450 ||
      (navigator.deviceMemory && navigator.deviceMemory < 4)));
    const modelCacheKey = workspaceId + "/" + path;
    const position = this.capture();
    this.preferences = preferences;
    this.applyTypography();

    // A matching document is reusable only after its asynchronous renderer is ready.
    if (this.key === modelCacheKey &&
      this.source === source &&
      this.simple === !!simple &&
      (this.editor || this.pane?.isConnected)) {
      this.resize();
      this.restore(position);
      return;
    }

    const same = this.key === modelCacheKey;

    this.saveEditor();
    this.key = modelCacheKey;
    this.workspaceId = workspaceId;
    this.source = source;
    this.fingerprint = fingerprint;
    this.path = path;
    this.simple = !!simple;
    this.content.replaceChildren(uiText("p", "Preparing your source…", "source-loading"));

    if (!simple) {
      try {
        const api = await monaco();
        checkCancelled(signal);
        if (revision !== this.revision) {
          return;
        }

        let entry = modelCache.get(modelCacheKey);
        if (!entry || entry.model.getValue() !== source) {
          entry?.model.dispose();
          entry = {
            workspaceId,
            model: api.editor.createModel(
              source,
              "markdown",
              api.Uri.parse(
                "markvibe://" + encodeURIComponent(workspaceId) + "/" +
                path.split("/").map(encodeURIComponent).join("/")
              )
            ),
            users: 0
          };
        }

        entry.users = 1;
        remember(modelCacheKey, entry);
        this.content.replaceChildren();
        this.editor = api.editor.create(this.content, {
          model: entry.model,
          readOnly: true,
          domReadOnly: true,
          wordWrap: this.wrap ? "on" : "off",
          lineNumbers: "on",
          minimap: { enabled: false },
          fontSize: this.typography.fontSize,
          lineHeight: this.typography.lineHeight,
          scrollBeyondLastLine: false,
          padding: { top: this.typography.topPadding, bottom: bottomPadding + this.zoomInset },
          theme: this.editorTheme(),
          automaticLayout: false,
          ariaLabel: t("Read-only Markdown source"),
          contextmenu: false,
          renderLineHighlight: "none"
        });

        if (entry.state) {
          this.editor.restoreViewState(entry.state);
        }

        this.scrollSubscription = this.editor.onDidScrollChange(() => this.scrollListener?.());
        this.selectionSubscription = this.editor.onDidChangeCursorSelection(() => this.selectionChanged?.());
        this.resize();
        if (same) {
          this.restore(position);
        }
        return;
      } catch (error) {
        if (signal?.aborted || revision !== this.revision) {
          return;
        }

        this.saveEditor();
        this.simple = true;
        this.emit({
          type: "status",
          message: "The lightweight source view is ready. Select and copy text as usual."
        });
      }
    }

    if (revision !== this.revision) {
      return;
    }

    this.renderPlain(source);
    await nextFrame();
    if (same) {
      this.restore(position);
    }
  }

  /** Render the read-only plain-text source fallback and retain its line navigation behavior. */
  renderPlain(source) {
    const lines = source.split("\n");
    this.lineCount = lines.length;
    const pane = document.createElement("div");
    pane.className = "plain-source";
    pane.tabIndex = 0;
    pane.setAttribute("role", "textbox");
    pane.setAttribute("aria-readonly", "true");
    pane.setAttribute("aria-multiline", "true");
    localize(pane, "Read-only Markdown source", "aria-label");

    if (lines.length > 12000) {
      const textarea = document.createElement("textarea");
      textarea.readOnly = true;
      textarea.wrap = "off";
      textarea.className = "plain-textarea";
      textarea.value = source;
      localize(textarea, "Read-only Markdown source", "aria-label");
      pane.append(textarea);
      this.textarea = textarea;
      this.lineElements = null;
      textarea.addEventListener("scroll", () => this.scrollListener?.(), { passive: true });
    } else {
      this.textarea = null;
      const fragment = document.createDocumentFragment();

      /** Keep each source line separately addressable for navigation and selection. */
      lines.forEach((line, index) => {
        const row = document.createElement("div");
        row.className = "source-line";
        row.dataset.sourceLine = String(index + 1);
        const number = textElement("span", String(index + 1), "line-number");
        number.setAttribute("aria-hidden", "true");
        // Empty lines still need a measurable row in the plain-text view.
        row.append(number, textElement("span", line || "\u200b", "line-text"));
        fragment.append(row);
      });

      pane.append(fragment);
      this.lineElements = [...pane.children];
      pane.addEventListener("scroll", () => this.scrollListener?.(), { passive: true });
    }

    this.pane = pane;
    this.content.replaceChildren(pane);
  }

  /** Capture the source view's current source-line reading position. */
  capture() {
    if (this.editor) {
      const ranges = this.editor.getVisibleRanges();
      const line = ranges[0]?.startLineNumber || 1;
      const top = this.editor.getTopForLineNumber(line);
      const next = this.editor.getTopForLineNumber(
        Math.min(line + 1, this.editor.getModel().getLineCount())
      );
      return {
        blockId: "",
        fraction: 0,
        sourceLine: line + Math.max(0, this.editor.getScrollTop() - top) / Math.max(1, next - top)
      };
    }

    if (this.textarea) {
      return {
        blockId: "",
        fraction: 0,
        sourceLine: 1 + this.textarea.scrollTop / this.typography.lineHeight
      };
    }

    if (!this.lineElements?.length) {
      return {
        blockId: "",
        fraction: 0,
        sourceLine: 1
      };
    }

    const top = this.pane.scrollTop;
    let low = 0;
    let high = this.lineElements.length - 1;

    // Find the last row starting above the viewport, then retain progress within it.
    while (low < high) {
      const middle = Math.ceil((low + high) / 2);
      if (this.lineElements[middle].offsetTop - this.lineElements[0].offsetTop <= top) {
        low = middle;
      } else {
        high = middle - 1;
      }
    }

    const row = this.lineElements[low];
    const start = row.offsetTop - this.lineElements[0].offsetTop;
    return {
      blockId: "",
      fraction: 0,
      sourceLine: low + 1 + Math.max(0, top - start) / Math.max(1, row.offsetHeight)
    };
  }

  /** Restore a retained reading position through its source line. */
  restore(position) {
    this.scrollToLine(position.sourceLine || 1);
  }

  /** Scroll the Monaco editor or plain-text fallback to the requested source line. */
  scrollToLine(value) {
    const line = Math.max(1, Math.floor(value));
    const fraction = Math.max(0, value - line);

    if (this.editor) {
      const count = this.editor.getModel().getLineCount();
      const target = Math.min(line, count);
      const top = this.editor.getTopForLineNumber(target);
      const next = this.editor.getTopForLineNumber(Math.min(target + 1, count));
      this.editor.setScrollTop(top + Math.max(1, next - top) * fraction);
    } else if (this.textarea) {
      this.textarea.scrollTop = (line - 1 + fraction) * this.typography.lineHeight;
    } else if (this.lineElements?.length) {
      const row = this.lineElements[Math.min(line - 1, this.lineElements.length - 1)];
      this.pane.scrollTop = row.offsetTop - this.lineElements[0].offsetTop + row.offsetHeight * fraction;
    }
  }

  /** Reuse document search for the existing source-toolbar bridge command. */
  find(query) {
    const result = findDocument([this], { workspaceId: this.workspaceId, path: this.path, query, view: "source" });
    if (query && !result.total) {
      this.emit({ type: "status", message: "No source matches found." });
    }
    return result;
  }

  /** Preserve the existing Monaco base for explicitly selected code themes. */
  editorTheme() {
    const dark = document.documentElement.dataset.theme === "dark";
    const preference = this.preferences?.[dark ? "darkCodeTheme" : "lightCodeTheme"] ?? "auto";
    this.container.toggleAttribute("data-explicit-source-theme", preference !== "auto");
    if (this.contrast.matches) {
      return matchMedia("(prefers-color-scheme: dark)").matches ? "hc-black" : "hc-light";
    }
    return preference === "auto" && rendererTheme?.light && rendererTheme?.dark
      ? dark ? "markvibe-source-dark" : "markvibe-source-light"
      : dark ? "vs-dark" : "vs";
  }

  /** Refresh Monaco's appearance and translated accessible editor label. */
  async theme(preferences = this.preferences) {
    this.preferences = preferences;
    const editor = this.editor;
    if (editor) {
      const api = await monaco();
      if (this.editor === editor) {
        api.editor.setTheme(this.editorTheme());
        editor.updateOptions({ ariaLabel: t("Read-only Markdown source") });
      }
    }
  }

  /** Set fully sized Code typography or a more compact width-aware Split typography. */
  applyTypography() {
    const full = this.container.closest("#surface")?.dataset.view === "source";
    const typography = full ? fullTypography : splitTypography;
    if (typography === this.typography) {
      return;
    }
    this.typography = typography;
    this.container.toggleAttribute("data-full-source", full);
    this.content.style.setProperty("--source-font-size", String(typography.fontSize) + "px");
    this.content.style.setProperty("--source-line-height", String(typography.lineHeight) + "px");
    this.content.style.setProperty("--source-top-padding", String(typography.topPadding) + "px");
    this.sourceWidth = undefined;
    this.editor?.updateOptions({
      fontSize: typography.fontSize, lineHeight: typography.lineHeight,
      padding: { top: typography.topPadding, bottom: bottomPadding + this.zoomInset }
    });
  }

  /** Recompute the active editor layout after its host dimensions change. */
  resize() {
    const width = Math.floor(this.body.clientWidth / this.zoom);
    const height = Math.floor(this.body.clientHeight / this.zoom);
    if (!width || !height) {
      return;
    }
    if (this.zoom === 1) {
      this.content.style.removeProperty("zoom");
      this.content.style.removeProperty("width");
      this.content.style.removeProperty("height");
      this.content.style.removeProperty("flex");
    } else {
      this.content.style.zoom = String(this.zoom);
      this.content.style.width = String(width) + "px";
      this.content.style.height = String(height) + "px";
      this.content.style.flex = "none";
    }
    this.editor?.layout({ width, height });
  }

  /** Scale Monaco and fallback content, keeping their logical viewport inside the physical pane. */
  setZoom(percent, wrap, bottomInset) {
    this.zoom = percent / 100;
    const inset = Math.ceil(bottomInset / this.zoom);
    if (inset !== this.zoomInset) {
      this.zoomInset = inset;
      this.content.style.setProperty("--source-zoom-inset", String(inset) + "px");
      this.editor?.updateOptions({ padding: { top: this.typography.topPadding, bottom: bottomPadding + inset } });
    }
    if (this.wrap !== wrap) {
      this.wrap = wrap;
      this.content.toggleAttribute("data-zoom-nowrap", !wrap);
      this.editor?.updateOptions({ wordWrap: wrap ? "on" : "off" });
    }
    this.resize();
  }

  /** Return the physical extent of laid-out code, including the editor's line-number gutter. */
  zoomExtent(horizontal) {
    if (this.editor) {
      const layout = this.editor.getLayoutInfo();
      const extent = horizontal
        ? layout.contentLeft + Math.max(this.naturalSourceWidth() + layout.verticalScrollbarWidth, this.editor.getContentWidth())
        : this.editor.getContentHeight();
      return extent * this.zoom;
    }
    if (horizontal) {
      const gutters = this.textarea ? 44 : 72;
      return (this.naturalSourceWidth() + gutters) * this.zoom;
    }
    const padding = this.typography.topPadding + bottomPadding;
    if (this.textarea) {
      return (this.lineCount * this.typography.lineHeight + padding) * this.zoom;
    }
    const first = this.lineElements?.[0];
    const last = this.lineElements?.at(-1);
    return first && last ? (last.offsetTop - first.offsetTop + last.offsetHeight + padding) * this.zoom : 0;
  }

  /** Measure the widest source line, including lines outside Monaco's virtualized viewport. */
  naturalSourceWidth() {
    if (this.sourceWidth !== undefined) {
      return this.sourceWidth;
    }
    const sample = this.editor?.getDomNode()?.querySelector(".view-line, .view-lines") ||
      this.textarea || this.lineElements?.[0]?.lastElementChild || this.content;
    const style = getComputedStyle(sample);
    const probe = document.createElement("span");
    probe.className = "source-width-sample";
    probe.style.fontFamily = style.fontFamily;
    probe.style.fontSize = style.fontSize;
    probe.style.fontWeight = style.fontWeight;
    probe.style.letterSpacing = style.letterSpacing;
    probe.style.tabSize = this.editor?.getModel()?.getOptions().tabSize ?? style.tabSize;
    probe.textContent = this.source || "\u200b";
    this.content.append(probe);
    this.sourceWidth = probe.getBoundingClientRect().width / this.zoom;
    probe.remove();
    return this.sourceWidth;
  }

  /** Invalidate pending renders and release editor state, observers and DOM resources. */
  dispose() {
    this.revision++;
    this.contrastLifecycle.abort();
    this.disposeFileContext();
    this.saveEditor();
    this.resizeObserver.disconnect();
    this.scrollListener = null;
    this.disposeRoot();
    this.container.remove();
  }
}
