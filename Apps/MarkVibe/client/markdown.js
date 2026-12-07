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
 * Modified with AI: OpenAI Codex; sanitized exact source selection attributes; 2026-10-11
 * Human guidance: Umberto Giacobbi; stateless scoped edits and a one-minute deadline
 * Modified with AI: OpenAI Codex; preserve reading position during column width changes; 2026-10-24
 * Human guidance: Umberto Giacobbi; use the available horizontal reading space
 * Evidence: AI-DEVELOPMENT-DISCLOSURE.md; .github/tasks/archive.md
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT (see LICENSE)
 *
 * VBWR E */

import DOMPurify from "dompurify";
import { acquireAsset, releaseAssets } from "./workspaces.js";
import { resourceUrl, safeExternal, checkCancelled, isMarkdown, nextFrame } from "./path.js";
import { t, localize, refreshTranslations } from "./i18n.js";
import { applyReaderTheme, decorateThemeArticle, resolveReaderTheme } from "./themes.js";
import { attachFileContext, fileContextTarget, fileSelection } from "./file-context.js";
import { clearDocumentFind } from "./document-find.js";
import { readShadowSelectionBoundaries } from "./document-selection.js";

const allowedTags = ["p", "h1", "h2", "h3", "h4", "h5", "h6", "a", "em", "strong", "del", "s", "sup", "sub", "mark",
  "ul", "ol", "li", "blockquote", "pre", "code", "table", "thead", "tbody", "tr", "th", "td", "hr", "br", "img", "input", "section", "div", "span",
  "details", "summary", "kbd", "ins", "small", "b", "i"];
const allowedAttributes = ["id", "class", "alt", "title", "href", "src", "start", "colspan", "rowspan", "type", "checked", "disabled",
  "data-block-id", "data-element-id", "data-source-start", "data-source-end", "data-md-start", "data-md-end", "data-mv-asset", "data-mv-path", "data-mv-anchor", "data-mv-external", "data-mv-blocked", "data-mv-attachment"];
/** Create a view root and its existing shared lifecycle cleanup boundary. */
export function createRoot(element, kind) {
  const container = document.createElement("div");
  container.className = "mv-dom-host";
  container.style.cssText = "position:absolute;inset:0;overflow:hidden;";
  container.dataset.theme = document.documentElement.dataset.theme || "light";
  container.dataset.documentStyle = document.documentElement.dataset.documentStyle || "technical";
  container.dataset.acrylic = document.documentElement.dataset.acrylic || "false";
  element.append(container);
  const root = container.attachShadow({ mode: "open" });
  const stylesheet = document.createElement("link");
  stylesheet.rel = "stylesheet";
  stylesheet.href = resourceUrl("css/content.css");
  root.append(stylesheet);
  if (kind === "source") {
    const editorStyles = document.createElement("link");
    editorStyles.rel = "stylesheet";
    editorStyles.href = resourceUrl("js/markvibe.css");
    root.append(editorStyles);
  }
  const body = document.createElement("div");
  body.className = "mv-view " + kind;
  const layout = body;
  root.append(layout);
  const localeController = new AbortController();
  window.addEventListener("markvibe-language-changed", () => refreshTranslations(root), { signal: localeController.signal });
  return { root, body, layout, container, disposeRoot: () => localeController.abort() };
}
/** Create an element whose caller-provided content is assigned as text rather than HTML. */
export function textElement(tag, text, className = "") {
  const element = document.createElement(tag);
  element.textContent = text;
  element.className = className;
  return element;
}
/** Builds a plain-text fallback for an image in the live or exported document. */
export function createMissingImageNotice(image, message) {
  const figure = image.ownerDocument.createElement("figure");
  figure.className = "missing-resource";
  figure.append(textElement("strong", image.alt || "Image unavailable"), textElement("span", message));
  const path = image.dataset.mvAsset;
  if (path) {
    figure.append(textElement("code", path));
  }
  return figure;
}
/** Create a UI text element and retain its translation key for language refreshes. */
export function uiText(tag, key, className = "", ...values) {
  return localize(textElement(tag, "", className), key, "textContent", ...values);
}
/** Sanitize managed-rendered Markdown and retain only the supported local content structure. */
export function prepareMarkdown(model) {
  // model: the shared C# Markdig model. Reader and export use the same DOM boundary.
  const fragment = DOMPurify.sanitize(model.html, {
    ALLOWED_TAGS: allowedTags,
    ALLOWED_ATTR: allowedAttributes,
    ALLOW_DATA_ATTR: false,
    RETURN_DOM_FRAGMENT: true
  });
  for (const image of fragment.querySelectorAll("img")) {
    image.removeAttribute("src");
    image.removeAttribute("srcset");
    image.loading = "lazy";
    image.decoding = "async";
  }
  for (const input of fragment.querySelectorAll("input")) {
    input.type = "checkbox";
    input.disabled = true;
    input.removeAttribute("name");
  }
  for (const element of fragment.querySelectorAll("[id]")) {
    element.removeAttribute("id");
  }
  [...fragment.querySelectorAll("h1,h2,h3,h4,h5,h6")].forEach((heading, index) => {
    if (model.headings[index]) {
      heading.id = model.headings[index].id;
    }
  });
  for (const link of fragment.querySelectorAll("a")) {
    const external = safeExternal(link.dataset.mvExternal || link.getAttribute("href") || "");
    link.removeAttribute("href");
    if (link.dataset.mvPath) {
      link.href = "#doc=" + encodeURIComponent(link.dataset.mvPath) + "&anchor=" + encodeURIComponent(link.dataset.mvAnchor || "");
    }
    else if (external) {
      link.href = external;
      link.target = "_blank";
      link.rel = "noopener noreferrer";
      link.dataset.mvExternal = external;
    }
    else {
      link.setAttribute("aria-disabled", "true");
      link.tabIndex = 0;
    }
  }
  return fragment;
}

/** Load the highlighter only for a document with eligible code and retain plain text if it is unavailable. */
export async function highlightCode(article, signal) {
  const blocks = [...article.querySelectorAll("pre code:not(.language-mermaid)")]
    .filter(code => code.textContent.length <= 60000);
  if (!blocks.length || signal?.aborted) {
    return false;
  }
  let highlighter;
  try {
    ({ default: highlighter } = await import("highlight.js/lib/common"));
  } catch {
    return false;
  }
  for (const code of blocks) {
    if (signal?.aborted) {
      return false;
    }
    try {
      highlighter.highlightElement(code);
    } catch {
      // A failed code block stays readable; other languages in the document can still be highlighted.
    }
  }
  return true;
}

/** Open containing disclosures before measuring a source or outline navigation target. */
function revealDetails(element) {
  let disclosure = element.closest("details");
  while (disclosure) {
    disclosure.open = true;
    disclosure = disclosure.parentElement?.closest("details");
  }
}

/** Read a bounded relative Markdown reference from inline code for native resolution. */
function inlineMarkdownPath(text) {
  const literal = text.trim();
  if (literal.length > 4096 || /[\u0000-\u001f\u007f-\u009f]/u.test(literal)) {
    return null;
  }
  const [path] = literal.split("#", 1);
  return !path.startsWith("/") && !path.startsWith("\\") && !/[<>:"|?*]/u.test(path) && isMarkdown(path)
    ? literal : null;
}

export class MarkdownHost {
  /** Mount the reader host and register navigation, position and resize handlers. */
  constructor(element, id, emit) {
    Object.assign(this, createRoot(element, "reader"));
    this.id = id;
    this.emit = emit;
    this.revision = 0;
    this.abort = new AbortController();
    this.body.tabIndex = 0;
    this.body.setAttribute("role", "document");
    localize(this.body, "Rendered Markdown document", "aria-label");
    this.body.addEventListener("click", event => this.click(event));
    this.disposeFileContext = attachFileContext(this.body, emit,
      (target, event) => fileContextTarget(this, target, event),
      () => fileSelection(this),
      (target, event) => fileContextTarget(this, target, event, false));
    this.body.addEventListener("scroll", () => {
      this.scrollListener?.();
      clearTimeout(this.historyTimer);
      this.historyTimer = setTimeout(() => this.positionListener?.(this.capture()), 220);
    }, { passive: true });
  }
  /** Change only reader width, retaining the current source-backed reading position. */
  setExpanded(expanded) {
    const width = expanded ? "expanded" : "column";
    if (this.container.dataset.readerWidth === width) {
      return;
    }

    const visible = this.model && this.body.clientHeight > 0;
    const position = visible ? this.capture() : null;
    this.container.dataset.readerWidth = width;
    if (position) {
      // Read the new block geometry only after changing width; no content is replaced.
      this.restore(position);
    }
  }
  /** Replace reader content and its local asset leases while rejecting obsolete asynchronous work. */
  async render({ document: model, workspaceId, position, anchor, prepareMedia }, signal) {
    clearDocumentFind(this);
    this.stopDecorations();
    const revision = ++this.revision;
    this.abort.abort();
    const rendering = new AbortController();
    this.abort = rendering;
    /** Release queued reader asset work when its render operation is cancelled. */
    const abort = () => rendering.abort();
    signal?.addEventListener("abort", abort, { once: true });
    this.observer?.disconnect();
    releaseAssets(this.id);
    this.workspaceId = workspaceId;
    this.model = model;
    const fragment = prepareMarkdown(model);
    prepareMedia?.(fragment);
    const top = document.createElement("header");
    top.className = "document-meta";
    top.append(textElement("span", model.path, "eyebrow"), uiText("span", "{0} min read", "reading-time", Math.max(1, Math.ceil(fragment.textContent.split(/\s+/u).length / 220))));
    this.article = document.createElement("article");
    this.article.className = "markdown";
    this.article.append(fragment);
    this.body.replaceChildren(top, this.article);
    this.readerTheme = resolveReaderTheme(this.preferences, this.container.dataset.theme);
    applyReaderTheme(this.root, this.article, this.readerTheme);
    this.blocks = [...this.article.querySelectorAll("section[data-source-start]")];
    this.assetQueue = [];
    const images = [...this.article.querySelectorAll("img")].slice(0, 96);
    for (const image of [...this.article.querySelectorAll("img")].slice(96)) {
      this.missingImage(image, "This page has reached its image display limit.");
    }
    /** Queue a visible local image for bounded asynchronous loading. */
    const enqueue = image => {
      if (image.dataset.loading) {
        return;
      }
      image.dataset.loading = "true";
      this.assetQueue.push(image);
      this.loadNextAssets(revision);
    };
    if (typeof IntersectionObserver === "function") {
      this.observer = new IntersectionObserver(entries => {
        for (const item of entries) if (item.isIntersecting) {
          this.observer.unobserve(item.target);
          enqueue(item.target);
        }
      }, { root: this.body, rootMargin: "400px" });
      for (const image of images) {
        this.observer.observe(image);
      }
    } else {
      for (const image of images) {
        enqueue(image);
      }
    }
    try {
      await nextFrame();
      checkCancelled(signal);
      if (revision !== this.revision || rendering.signal.aborted) {
        return;
      }
      if (position) {
        this.restore(position);
      }
      else if (anchor) {
        this.anchor(anchor);
      }
      else {
        this.body.scrollTop = 0;
      }
      // Release the startup overlay with the styled text and its intended reading position already in the DOM.
      if (document.getElementById("startup")?.hidden === false && this.body.clientHeight > 0 && this.article.childElementCount) {
        window.dispatchEvent(new Event("markvibe-startup-ready"));
      }
      this.decorationFrame = requestAnimationFrame(() => {
        this.decorationFrame = null;
        if (revision === this.revision && !rendering.signal.aborted) {
          this.watchDiagrams();
          void this.highlightReader(this.article, rendering.signal);
        }
      });
    } finally {
      signal?.removeEventListener("abort", abort);
    }
  }
  /** Decorate code after the first paint while retaining the latest theme and rejecting stale readers. */
  async highlightReader(article, signal) {
    if (await highlightCode(article, signal) && !signal.aborted && this.article === article) {
      decorateThemeArticle(article, this.readerTheme);
      clearDocumentFind(this);
    }
  }

  /** Cancel pending presentation jobs and release the diagram frame on navigation, disposal or theme replacement. */
  stopDecorations() {
    if (this.decorationFrame != null) {
      cancelAnimationFrame(this.decorationFrame);
      this.decorationFrame = null;
    }
    this.diagramObserver?.disconnect();
    this.diagramObserver = null;
    this.diagramController?.abort();
    this.diagramController = null;
  }

  /** Render only diagrams entering the reader or its nearby margin; export always uses its separate full pass. */
  watchDiagrams() {
    const article = this.article;
    const appearance = this.container.dataset.theme;
    if (this.diagramController && this.diagramAppearance === appearance) {
      return;
    }
    this.diagramObserver?.disconnect();
    this.diagramController?.abort();
    const controller = new AbortController();
    this.diagramController = controller;
    this.diagramAppearance = appearance;
    const diagrams = [...article.querySelectorAll(".mv-diagram")]
      .filter(diagram => diagram.dataset.diagramSource || diagram.querySelector("code.language-mermaid"));
    if (!diagrams.length) {
      return;
    }
    if (typeof IntersectionObserver !== "function") {
      void this.drawDiagrams(diagrams, appearance, controller.signal);
      return;
    }
    const observer = new IntersectionObserver(entries => {
      const approaching = [];
      for (const entry of entries) {
        if (entry.isIntersecting) {
          approaching.push(entry.target);
          observer.unobserve(entry.target);
        }
      }
      if (approaching.length) {
        void this.drawDiagrams(approaching, appearance, controller.signal);
      }
    }, { root: this.body, rootMargin: "400px 0px" });
    this.diagramObserver = observer;
    for (const diagram of diagrams) {
      observer.observe(diagram);
    }
  }

  /** Prepare a batch away from the live DOM, then preserve the user's position at commit time. */
  async drawDiagrams(elements, appearance, signal) {
    if (signal.aborted) {
      return;
    }
    const replacements = elements.map(element => element.cloneNode(true));
    let mountDiagramZoom;
    try {
      const diagrams = await import("./diagrams.js");
      mountDiagramZoom = diagrams.mountDiagramZoom;
      if (signal.aborted) {
        return;
      }
      await diagrams.renderDiagrams(replacements, () => !signal.aborted, appearance, signal);
    } catch {
      // The source fence remains readable if the optional renderer cannot be loaded.
      return;
    }
    if (signal.aborted) {
      return;
    }
    // Scrolling during a slow diagram render must win. Sample immediately before the synchronous replacement.
    const position = this.body.scrollTop > 0 ? this.capture() : null;
    clearDocumentFind(this);
    for (const [index, element] of elements.entries()) {
      const replacement = replacements[index];
      element.dataset.diagramSource = replacement.dataset.diagramSource;
      element.replaceChildren(...replacement.childNodes);
      mountDiagramZoom(element, signal);
    }
    if (position) {
      this.restore(position);
    }
  }
  /** Load queued local images within the retained reader asset concurrency limit. */
  async loadNextAssets(revision) {
    this.activeAssets ??= 0;
    while (this.assetQueue.length && this.activeAssets < 2 && revision === this.revision) {
      const image = this.assetQueue.shift();
      this.activeAssets++;
      (async () => {
        try {
          if (!image.dataset.mvAsset) {
            return this.missingImage(image, "Remote or unsafe image not loaded.");
          }
          const lease = await acquireAsset(this.workspaceId, image.dataset.mvAsset, this.id, this.abort.signal);
          if (revision !== this.revision) {
            return;
          }
          image.src = lease.url;
          image.addEventListener("error", () => this.missingImage(image, "This image could not be displayed."), { once: true });
          image.addEventListener("load", () => this.resize(), { once: true });
        } catch (error) {
          if (revision === this.revision && !this.abort.signal.aborted) {
            this.missingImage(image, error.message);
          }
        } finally {
          this.activeAssets--;
          if (this.assetQueue?.length) {
            this.loadNextAssets(this.revision);
          }
        }
      })();
    }
  }
  /** Replace an unavailable local image with its existing resource recovery message. */
  missingImage(image, message) {
    if (!image.isConnected && this.article && !this.article.contains(image)) {
      return;
    }
    const figure = createMissingImageNotice(image, message);
    if (image.dataset.elementId) {
      figure.dataset.elementId = image.dataset.elementId;
    }
    clearDocumentFind(this);
    image.replaceWith(figure);
  }
  /** Route document links and inline path gestures from the rendered article. */
  click(event) {
    const target = event.target;
    if (!(target instanceof Element) || !this.article?.contains(target)) {
      return;
    }
    const link = target.closest("a");
    if (!link) {
      this.clickMarkdownPath(event, target);
      return;
    }
    if (!this.article.contains(link) || link.dataset.mvExternal) {
      return;
    }
    event.preventDefault();
    if (link.dataset.mvPath) {
      this.emit({ type: "navigate", path: link.dataset.mvPath, anchor: link.dataset.mvAnchor || "" });
    }
    else {
      this.emit({
        type: "status",
        message: link.dataset.mvAttachment ? "This attachment is available in the opened folder. The viewer opens Markdown pages and images." : "This link is unavailable or points outside the opened workspace."
      });
    }
  }
  /** Send a Ctrl+click on an unselected inline path with the identity of the clicked article. */
  clickMarkdownPath(event, target) {
    if (this.preferences?.recognizeMarkdownPaths === false || event.defaultPrevented ||
        event.button !== 0 || !event.ctrlKey || event.altKey || event.metaKey || event.shiftKey) {
      return;
    }
    const code = target.closest("code");
    if (!code || code.closest("pre")) {
      return;
    }
    const path = inlineMarkdownPath(code.textContent);
    if (!path || readShadowSelectionBoundaries(this.root)) {
      return;
    }
    event.preventDefault();
    this.emit({
      type: "markdown-path", path,
      workspaceId: this.workspaceId, documentPath: this.model.path, fingerprint: this.model.fingerprint
    });
  }
  /** Read a source block's offset within the reader's scrollable document area. */
  topOf(block) {
    return block.getBoundingClientRect().top - this.body.getBoundingClientRect().top + this.body.scrollTop;
  }
  /** Capture a source-backed block, fraction and source line for the visible reader position. */
  capture() {
    const visibleBlocks = this.blocks?.filter(block => !block.closest("details:not([open])")) || [];
    if (!visibleBlocks.length) {
      return { blockId: "", fraction: 0, sourceLine: 1 };
    }
    const target = this.body.scrollTop + 24;
    let index = 0;
    while (index + 1 < visibleBlocks.length && this.topOf(visibleBlocks[index + 1]) <= target) {
      index++;
    }
    const block = visibleBlocks[index];
    const next = visibleBlocks[index + 1];
    const start = this.topOf(block);
    const end = next ? this.topOf(next) : start + block.getBoundingClientRect().height;
    const fraction = Math.min(1, Math.max(0, (target - start) / Math.max(1, end - start)));
    const first = Number(block.dataset.sourceStart);
    const last = next ? Number(next.dataset.sourceStart) : Number(block.dataset.sourceEnd) + 1;
    return { blockId: block.dataset.blockId, fraction, sourceLine: first + (last - first) * fraction };
  }
  /** Restore a retained reader position against the current source-backed blocks. */
  restore(position) {
    const block = this.blocks?.find(item => item.dataset.blockId === position.blockId);
    if (!block) {
      this.scrollToLine(position.sourceLine || 1);
      return;
    }
    revealDetails(block);
    const index = this.blocks.indexOf(block);
    const next = this.blocks.slice(index + 1).find(item => !item.closest("details:not([open])"));
    const top = this.topOf(block);
    const bottom = next ? this.topOf(next) : top + block.getBoundingClientRect().height;
    this.body.scrollTop = Math.max(0, top + Math.min(1, Math.max(0, position.fraction || 0)) * (bottom - top) - 24);
  }
  /** Scroll to the rendered block corresponding to the requested source line. */
  scrollToLine(line) {
    if (!this.blocks?.length) {
      return;
    }
    let index = 0;
    while (index + 1 < this.blocks.length && Number(this.blocks[index + 1].dataset.sourceStart) <= line) {
      index++;
    }
    const block = this.blocks[index];
    const next = this.blocks[index + 1];
    const start = Number(block.dataset.sourceStart);
    const end = next ? Number(next.dataset.sourceStart) : Number(block.dataset.sourceEnd) + 1;
    const fraction = Math.max(0, Math.min(1, (line - start) / Math.max(1, end - start)));
    this.restore({ blockId: block.dataset.blockId, fraction, sourceLine: line });
  }
  /** Scroll to a heading or source-backed outline element without interpreting an arbitrary selector. */
  anchor(id) {
    const heading = this.root.getElementById(id)
      || [...this.article.querySelectorAll("[data-element-id]")].find(element => element.dataset.elementId === id);
    if (!heading) {
      this.emit({
        type: "status",
        message: "This heading is no longer available. The page has been opened from the beginning."
      });
      this.body.scrollTop = 0;
      return;
    }
    revealDetails(heading);
    this.body.scrollTop = heading.getBoundingClientRect().top - this.body.getBoundingClientRect().top + this.body.scrollTop - 24;
    heading.tabIndex = -1;
    heading.focus({ preventScroll: true });
  }
  /** Apply the current theme immediately; refresh approaching diagrams when their light/dark palette changes. */
  retheme(isCurrent = () => true) {
    if (!this.article || !isCurrent() || this.abort.signal.aborted) {
      return;
    }
    this.readerTheme = resolveReaderTheme(this.preferences, this.container.dataset.theme);
    applyReaderTheme(this.root, this.article, this.readerTheme);
    if (this.diagramController) {
      this.watchDiagrams();
    }
  }
  /** Refresh the captured position after the reader host's layout changes. */
  resize() {
    this.scrollListener?.();
  }


  /** Cancel reader work and release local asset leases, observers and DOM resources. */
  dispose() {
    clearDocumentFind(this);
    this.revision++;
    this.stopDecorations();
    this.disposeFileContext();
    this.abort.abort();
    this.observer?.disconnect();
    clearTimeout(this.historyTimer);
    releaseAssets(this.id);
    this.scrollListener = null;
    this.positionListener = null;
    this.disposeRoot();
    this.container.remove();
  }
}
