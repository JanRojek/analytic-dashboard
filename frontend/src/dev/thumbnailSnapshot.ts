import {
  applyCaptureStyles,
  applyStyle,
  captureExcluded,
  cloneInSlices,
  cloneOptimized,
  cloneReference,
  embedImages,
  embedWebFonts,
  getFontCss,
  getStyleProperties,
  nodeToDataURL,
  wrap,
  type Bounds,
  type Options,
} from "../features/analytics/thumbnails/htmlToImage";

import type { CaptureObserver } from "./thumbnailMeasurements";

type Tile = { offset: number; width: number; height: number };

export type SnapshotOptions = {
  baseline: boolean;
  includeWidget?: (widget: Element) => boolean;
  freshFonts?: boolean;
  fullStyles?: boolean;
  useBlob?: boolean;
  tile?: Tile;
  yieldClone?: () => Promise<void>;
  backgroundColor?: string;
};

export async function prepareThumbnailSnapshot(
  source: HTMLElement,
  bounds: Bounds,
  measurement: CaptureObserver,
  {
    baseline,
    includeWidget,
    freshFonts,
    fullStyles,
    useBlob,
    tile,
    backgroundColor,
    yieldClone,
  }: SnapshotOptions,
) {
  const svgLabels: CSSStyleDeclaration[] = [];
  let visitedElements = 1;
  const options: Options = {
    ...bounds,
    pixelRatio: 1,
    backgroundColor,
    style: { overflow: "hidden" },
    filter: (node) => {
      if (!(node instanceof Element)) return true;
      if (node.matches(captureExcluded)) return false;
      if (
        includeWidget &&
        node.classList.contains("react-grid-item") &&
        !includeWidget(node)
      ) {
        return false;
      }
      visitedElements++;
      if (node instanceof SVGSVGElement) {
        // html-to-image deep-clones SVG without styling the descendants.
        for (const label of node.querySelectorAll("text")) {
          svgLabels.push(getComputedStyle(label));
        }
      }
      return true;
    },
  };
  if (!baseline && !fullStyles) {
    options.includeStyleProperties = getStyleProperties();
  }

  const { clone, maxSliceMs, slices } = await measurement.measureAsync(
    "cloneMs",
    async () => {
      if (yieldClone) return cloneInSlices(source, options, yieldClone);
      const clone = await (
        baseline || fullStyles ? cloneReference : cloneOptimized
      )(source, options, true);
      return { clone, maxSliceMs: 0, slices: 0 };
    },
  );
  if (!clone) throw new Error("The capture source could not be cloned.");
  await measurement.measureAsync("fontsMs", async () => {
    if (!baseline && !freshFonts) {
      options.fontEmbedCSS = await getFontCss(clone);
    }
    await embedWebFonts(clone, options);
  });
  await measurement.measureAsync("assetsMs", () => embedImages(clone, options));

  if (yieldClone) await yieldClone();
  const svg = await measurement.measureAsync("serializeMs", async () => {
    if (baseline) {
      // Preserve toSvg() plus F3.2E's round-trip for styling SVG text.
      applyStyle(clone, options);
      const intermediate = await nodeToDataURL(
        clone,
        bounds.width,
        bounds.height,
      );
      const documentCopy = new DOMParser().parseFromString(
        decodeURIComponent(intermediate.slice(intermediate.indexOf(",") + 1)),
        "image/svg+xml",
      );
      applyCaptureStyles(documentCopy.documentElement, svgLabels);
      return documentCopy.documentElement;
    }
    applyCaptureStyles(clone, svgLabels);
    if (!tile) return wrap(applyStyle(clone, options), bounds);

    Object.assign(clone.style, {
      position: "absolute",
      inset: `${tile.offset}px auto auto ${tile.offset}px`,
      width: `${tile.width}px`,
      height: `${tile.height}px`,
      margin: "0",
      transform: "none",
      translate: "none",
    });
    const container = document.createElement("div");
    Object.assign(container.style, {
      position: "relative",
      width: `${bounds.width}px`,
      height: `${bounds.height}px`,
      overflow: "hidden",
    });
    container.append(clone);
    return wrap(container, bounds);
  });

  const content = measurement.measure("serializeMs", () =>
    new XMLSerializer().serializeToString(svg),
  );
  return {
    visitedElements,
    maxSliceMs,
    slices,
    // Both encodings are tested. Blob SVGs with foreignObject can taint a canvas.
    url: useBlob
      ? URL.createObjectURL(new Blob([content], { type: "image/svg+xml" }))
      : "data:image/svg+xml;charset=utf-8," +
        measurement.measure("serializeMs", () => encodeURIComponent(content)),
    serializedChars: content.length,
  };
}
