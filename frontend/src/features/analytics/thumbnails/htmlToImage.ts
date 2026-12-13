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
// Copy resolved physical longhands for the chart HTML and SVG roots. SVG
// descendants keep their attributes, with text restored by applyCaptureStyles.
// Recheck the lab images in both engines when changing widget styles.
const chartStyles = new Set(
  `display visibility position top right bottom left z-index float clear
box-sizing width height min-width min-height max-width max-height aspect-ratio
margin-top margin-right margin-bottom margin-left padding-top padding-right padding-bottom padding-left
overflow-x overflow-y scrollbar-width scrollbar-gutter
flex-direction flex-wrap flex-grow flex-shrink flex-basis order
grid-template-columns grid-template-rows grid-auto-flow grid-auto-columns grid-auto-rows
grid-column-start grid-column-end grid-row-start grid-row-end
align-items align-content align-self justify-items justify-content justify-self row-gap column-gap
color opacity background-color background-image background-position-x background-position-y background-size background-repeat background-origin background-clip
border-top-width border-right-width border-bottom-width border-left-width
border-top-color border-right-color border-bottom-color border-left-color
border-top-style border-right-style border-bottom-style border-left-style
border-top-left-radius border-top-right-radius border-bottom-right-radius border-bottom-left-radius
box-shadow border-spacing border-collapse table-layout caption-side empty-cells list-style-type list-style-position
font-family font-size font-weight font-style font-stretch font-kerning font-feature-settings font-variation-settings font-variant-numeric font-variant-ligatures
line-height letter-spacing word-spacing white-space white-space-collapse text-wrap-mode text-wrap-style text-overflow text-align text-indent text-transform text-shadow
text-decoration-line text-decoration-color text-decoration-style vertical-align word-break overflow-wrap hyphens direction unicode-bidi writing-mode
transform transform-origin transform-box translate rotate scale clip clip-path mask-image mask-size mask-position mask-repeat mask-mode filter
fill fill-opacity stroke stroke-width stroke-opacity stroke-linecap stroke-linejoin stroke-dasharray text-anchor shape-rendering text-rendering content`.split(
    /\s+/,
  ),
);

let standardStyleProperties: string[] | undefined;
export function getStyleProperties() {
  standardStyleProperties ??= Array.from(
    getComputedStyle(document.documentElement),
  ).filter((name) => chartStyles.has(name));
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
