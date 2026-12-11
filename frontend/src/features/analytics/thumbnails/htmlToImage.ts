// html-to-image's public API clones an entire tree without yielding.
// Keep all private imports here and rerun browser capture tests on updates.
import type { Options } from "html-to-image/es/types";
import { applyStyle } from "html-to-image/es/apply-style";
import { cloneNode as cloneReference } from "html-to-image/es/clone-node";
import { embedImages } from "html-to-image/es/embed-images";
import { embedWebFonts, getWebFontCSS } from "html-to-image/es/embed-webfonts";
import { nodeToDataURL } from "html-to-image/es/util";
import { cloneNode as cloneOptimized } from "html-to-image/lib/clone-node";

export {
  applyStyle,
  cloneReference,
  cloneOptimized,
  embedImages,
  embedWebFonts,
  nodeToDataURL,
  type Options,
};

// 1.11.13 caches the first property list per module. The CJS clone can use
// the allowlist without changing the dev lab's ESM full-style baseline.
let standardStyleProperties: string[] | undefined;
export function getStyleProperties() {
  standardStyleProperties ??= Array.from(
    getComputedStyle(document.documentElement),
  ).filter((name) => !name.startsWith("--"));
  return standardStyleProperties;
}

let fontEmbedCSS: Promise<string> | undefined;

export const captureExcluded =
  "button, [role=tooltip], .react-resizable-handle, .react-grid-placeholder, [data-thumbnail-result]";
const namespace = "http://www.w3.org/2000/svg";
export type Bounds = { width: number; height: number };
export function getFontCss(reference: HTMLElement) {
  fontEmbedCSS ??= getWebFontCSS(reference, {}).catch((error: unknown) => {
    fontEmbedCSS = undefined;
    throw error;
  });
  return fontEmbedCSS;
}

export function applyCaptureStyles(
  root: Element,
  svgLabels: CSSStyleDeclaration[],
) {
  const labels = root.querySelectorAll<SVGTextElement>("svg text");
  if (labels.length !== svgLabels.length) {
    throw new Error("The SVG labels changed during capture.");
  }
  labels.forEach((label, index) => {
    const source = svgLabels[index];
    label.style.fill = source.fill;
    label.style.fontFamily = source.fontFamily;
    label.style.fontSize = source.fontSize;
    label.style.fontWeight = source.fontWeight;
    label.style.letterSpacing = source.letterSpacing;
  });
  for (const table of root.querySelectorAll<HTMLElement>(".results-table")) {
    table.style.scrollbarWidth = "none";
  }
}

export function wrap(node: HTMLElement, { width, height }: Bounds) {
  const svg = document.createElementNS(namespace, "svg");
  svg.setAttribute("width", String(width));
  svg.setAttribute("height", String(height));
  svg.setAttribute("viewBox", `0 0 ${width} ${height}`);
  const content = document.createElementNS(namespace, "foreignObject");
  content.setAttribute("width", "100%");
  content.setAttribute("height", "100%");
  content.setAttribute("externalResourcesRequired", "true");
  content.append(node);
  svg.append(content);
  return svg;
}

export async function cloneInSlices(
  source: HTMLElement,
  options: Options,
  yieldClone: () => Promise<void>,
  budget = () => 12,
  observeNode?: (duration: number, svg: boolean) => void,
) {
  const shallow = { ...options, filter: () => false };
  let sliceStarted = performance.now();
  let maxSliceMs = 0;
  let slices = 1;

  async function copy(node: Node, isRoot = false): Promise<Node | null> {
    if (!(node instanceof Element)) return node.cloneNode(false);

    const elapsed = performance.now() - sliceStarted;
    if (elapsed >= budget()) {
      maxSliceMs = Math.max(maxSliceMs, elapsed);
      await yieldClone();
      sliceStarted = performance.now();
      slices++;
    }
    const cloneStarted = performance.now();
    if (!isRoot && options.filter && !options.filter(node as HTMLElement))
      return null;

    const clone = await cloneOptimized(node as HTMLElement, shallow, true);
    observeNode?.(
      performance.now() - cloneStarted,
      node instanceof SVGSVGElement,
    );
    // The pinned library already deep-clones SVG. Slice only the surrounding HTML.
    if (!clone || node instanceof SVGSVGElement) return clone;
    for (const child of node.childNodes) {
      const copied = await copy(child);
      if (copied) clone.append(copied);
    }
    return clone;
  }

  const clone = await copy(source, true);
  maxSliceMs = Math.max(maxSliceMs, performance.now() - sliceStarted);
  return {
    clone: clone instanceof HTMLElement ? clone : null,
    maxSliceMs,
    slices,
  };
}
