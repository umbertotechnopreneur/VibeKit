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
 * Evidence: AI-DEVELOPMENT-DISCLOSURE.md; .github/tasks/archive.md
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT (see LICENSE)
 *
 * VBWR E */

import { textElement } from "./markdown.js";
import { pause, makeId, resourceUrl } from "./path.js";
import { cleanDiagramSvg } from "./diagram-svg.js";
import { localize } from "./i18n.js";
import { ViewerZoomToolbar } from "./viewer-zoom-toolbar.js";

const minimumDiagramScale = 0.001;
const maximumDiagramScale = 4;
const diagramZoomSteps = [0.1, 0.25, 0.33, 0.5, 0.67, 0.8, 1, 1.25, 1.5, 2, 3, 4];

let queue = Promise.resolve();
const supported = /^(?:flowchart|graph|sequenceDiagram|classDiagram|stateDiagram(?:-v2)?|erDiagram|timeline|mindmap|pie|gantt)\b/u;

/** Await one channel reply, releasing the port and timer on completion, timeout or explicit cancellation. */
async function readReply(port, close = true, signal) {
  let timer;
  let abort;
  try {
    return await new Promise((resolve, reject) => {
      if (signal?.aborted) {
        reject(signal.reason);
        return;
      }
      abort = () => reject(signal.reason);
      signal?.addEventListener("abort", abort, { once: true });
      timer = setTimeout(() => reject(new Error("The diagram renderer did not respond.")), 30000);
      port.onmessage = event => resolve(event.data);
      port.onmessageerror = () => reject(new Error("Invalid diagram response."));
    });
  } finally {
    clearTimeout(timer);
    if (abort) {
      signal?.removeEventListener("abort", abort);
    }
    port.onmessage = null;
    port.onmessageerror = null;
    if (close) {
      port.close();
    }
  }
}

/** Open one opaque, network-blocked renderer for a serial batch of reader or export diagrams. */
function createRenderer(signal) {
  const frame = document.createElement("iframe");
  frame.setAttribute("sandbox", "allow-scripts");
  frame.setAttribute("aria-hidden", "true");
  frame.tabIndex = -1;
  frame.referrerPolicy = "no-referrer";
  frame.style.cssText = "position:absolute;left:-100000px;top:0;width:1024px;height:768px;visibility:hidden;";
  frame.src = resourceUrl("js/diagram-frame.html");

  const channel = new MessageChannel();
  const ready = readReply(channel.port1, false, signal);
  frame.addEventListener("load", () => {
    // A sandboxed origin has no targetable origin string. Send only the setup port here.
    frame.contentWindow.postMessage("markvibe-diagrams", "*", [channel.port2]);
  }, { once: true, signal });
  document.body.append(frame);

  /** Remove the sandbox immediately when a preview closes, even while its render reply is pending. */
  function dispose() {
    signal?.removeEventListener("abort", dispose);
    channel.port1.close();
    channel.port2.close();
    frame.remove();
  }
  signal?.addEventListener("abort", dispose, { once: true });
  return {
    /** Send document text only through the channel bound to the loaded frame. */
    async render(id, source, dark) {
      if (await ready !== "ready") {
        throw new Error("The isolated diagram renderer is unavailable.");
      }
      const response = new MessageChannel();
      signal?.throwIfAborted();
      const result = readReply(response.port1, true, signal);
      channel.port1.postMessage({ id, source, dark }, [response.port2]);
      return await result;
    },
    dispose
  };
}

/** Render a bounded supported Mermaid diagram and sanitize its SVG before displaying it. */
async function renderOne(element, valid, appearance, renderer) {
  const source = element.dataset.diagramSource ?? element.querySelector("code")?.textContent ?? "";
  element.dataset.diagramSource = source;
  if (!valid()) {
    return;
  }
  try {
    if (source.length > 20000 || source.trimStart().startsWith("---") || source.includes("%%{") || /^\s*click\b/mu.test(source) || !supported.test(source.trimStart()) ||
      source.split(/\r?\n/u).length > 400) {
      throw new Error("This diagram uses unsupported configuration or exceeds the display limit.");
    }
    const dark = appearance ? appearance === "dark" : document.documentElement.dataset.theme === "dark";
    const id = "diagram-" + makeId().replaceAll("-", "");
    const markup = await renderer().render(id, source, dark);
    if (!valid()) {
      return;
    }
    const svg = cleanDiagramSvg(markup, id);
    svg.setAttribute("role", "img");
    svg.setAttribute("aria-label", "Diagram from " + source.split(/\r?\n/u)[0].slice(0, 120));
    const details = document.createElement("details");
    details.append(localize(textElement("summary", ""), "Diagram source"), textElement("pre", source));
    element.replaceChildren(svg, details);
  } catch (error) {
    if (!valid()) {
      return;
    }
    const details = document.createElement("details");
    details.open = true;
    details.append(textElement("summary", "Diagram unavailable"),
      textElement("p", "The rest of this page is ready to read. Check the diagram syntax in Source view.", "resource-message"),
      textElement("pre", source));
    element.replaceChildren(details);
  }
  await pause();
}
/** Limits a fitted SVG to positive scrollable dimensions even when one axis is very large. */
function boundDiagramScale(value) {
  return Math.min(maximumDiagramScale, Math.max(minimumDiagramScale, value));
}

/** Attaches the live diagram's independent zoom after mounting; rendered exports never use this path. */
export function mountDiagramZoom(diagram, signal) {
  const svg = diagram.querySelector(":scope > svg");
  const box = svg?.viewBox?.baseVal;
  if (!box || !Number.isFinite(box.width) || !Number.isFinite(box.height) ||
      box.width <= 0 || box.height <= 0 || signal.aborted) {
    return;
  }
  const width = box.width;
  const height = box.height;
  const details = diagram.querySelector(":scope > details");
  svg.style.removeProperty("max-width");
  const surface = textElement("div", "", "mv-diagram-surface");
  surface.style.setProperty("--mv-diagram-natural-height", height + "px");
  surface.style.setProperty("--mv-diagram-height-ratio", String(height / width));

  const viewport = textElement("div", "", "mv-diagram-viewport");
  viewport.tabIndex = 0;
  viewport.setAttribute("role", "region");
  viewport.setAttribute("aria-label", svg.getAttribute("aria-label") ?? "Diagram");
  const canvas = textElement("div", "", "mv-diagram-canvas");
  canvas.append(svg);
  viewport.append(canvas);

  let scale = 1;
  let fit = "both";
  const toolbar = new ViewerZoomToolbar(action => {
    if (signal.aborted) return;
    if (action === "in" || action === "out") {
      stepZoom(action === "in" ? 1 : -1);
    } else {
      fitAxis(action === "fit-width" ? "width" : "height");
    }
  });
  const stage = textElement("div", "", "mv-diagram-stage");
  stage.append(viewport, toolbar.element);
  surface.append(stage);
  if (details) {
    const footer = textElement("div", "", "mv-diagram-footer");
    footer.append(details);
    surface.append(footer);
  }
  diagram.replaceChildren(surface);

  /** Holds the viewport center stable while its actual scrollable SVG dimensions change. */
  function applyScale(value, anchor = true) {
    const centerX = (viewport.scrollLeft + viewport.clientWidth / 2) / Math.max(1, viewport.scrollWidth);
    const centerY = (viewport.scrollTop + viewport.clientHeight / 2) / Math.max(1, viewport.scrollHeight);
    scale = boundDiagramScale(value);
    svg.style.width = width * scale + "px";
    svg.style.height = height * scale + "px";
    if (anchor) {
      viewport.scrollLeft = centerX * viewport.scrollWidth - viewport.clientWidth / 2;
      viewport.scrollTop = centerY * viewport.scrollHeight - viewport.clientHeight / 2;
    }
    toolbar.update({
      percent: scale * 100, mode: fit && "fit-" + fit, canZoomIn: scale < maximumDiagramScale,
      canZoomOut: scale > minimumDiagramScale, canFitWidth: true, canFitHeight: true
    });
  }

  /** Measures only the diagram viewport, excluding the caption and zoom controls below it. */
  function fitToViewport() {
    const style = getComputedStyle(viewport);
    const availableWidth = viewport.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
    const availableHeight = viewport.clientHeight - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom);
    if (availableWidth <= 0 || availableHeight <= 0) {
      return;
    }
    const widthScale = availableWidth / width;
    const heightScale = availableHeight / height;
    applyScale(fit === "width" ? widthScale : fit === "height" ? heightScale : Math.min(widthScale, heightScale, 1), false);
    if (fit !== "height") {
      viewport.scrollLeft = 0;
    }
    if (fit !== "width") {
      viewport.scrollTop = 0;
    }
  }

  /** Keeps a fitted axis responsive until the user chooses an explicit scale. */
  function fitAxis(axis) {
    fit = axis;
    fitToViewport();
  }

  /** Steps through useful percentages and retains the visible center. */
  function stepZoom(direction) {
    fit = null;
    const next = direction > 0
      ? diagramZoomSteps.find(value => value > scale + 0.0001) ?? maximumDiagramScale
      : diagramZoomSteps.findLast(value => value < scale - 0.0001) ?? scale / 2;
    applyScale(next);
  }

  /** Leave enough scrollable clearance for the last node under the floating glass, including wrapped buttons. */
  function updateViewport() {
    if (signal.aborted) return;
    const inset = Math.ceil(toolbar.element.getBoundingClientRect().height) + 14 + "px";
    if (surface.style.getPropertyValue("--mv-diagram-tools-inset") !== inset) {
      surface.style.setProperty("--mv-diagram-tools-inset", inset);
    }
    if (fit) fitToViewport();
  }
  const observer = new ResizeObserver(updateViewport);
  observer.observe(viewport);
  observer.observe(toolbar.element);
  signal.addEventListener("abort", () => observer.disconnect(), { once: true });
  updateViewport();
}

/** Serialize Mermaid jobs; an optional signal releases the active sandbox when a preview is closed. */
export function renderDiagrams(elements, valid, appearance, signal) {
  /** Render this job's diagrams in order while stopping when their document generation is obsolete. */
  const job = async () => {
    let renderer;
    /** Load the isolated runtime once, after the first supported fence passes its limits. */
    const getRenderer = () => renderer ??= createRenderer(signal);
    try {
      for (const element of elements) {
        if (!valid()) {
          return;
        }
        await renderOne(element, valid, appearance, getRenderer);
      }
    } finally {
      renderer?.dispose();
    }
  };
  queue = queue.then(job, job);
  return queue;
}
