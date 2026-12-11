import {
  applyCaptureStyles,
  captureExcluded,
  cloneInSlices,
  embedImages,
  embedWebFonts,
  getFontCss,
  getStyleProperties,
  wrap,
  type Options,
} from "./htmlToImage";
import { nextFrame, yieldToBrowser } from "./thumbnailScheduling";
import { readThumbnailGeometry } from "./thumbnailSource";

const width = 960;
const height = 540;
const maxBytes = 512 * 1024;
const quality = 0.8;

type Geometry = NonNullable<ReturnType<typeof readThumbnailGeometry>>;

function clippedKpiRows(widget: HTMLElement) {
  const groups = widget.querySelector(".chart-group-kpis dl");
  if (
    !groups ||
    groups.scrollTop !== 0 ||
    groups.scrollHeight <= groups.clientHeight
  )
    return null;

  const start = groups.getBoundingClientRect().top + groups.clientTop;
  const bottom = start + groups.clientHeight;
  const rows = [...groups.children].filter(
    (row) => row.getBoundingClientRect().top >= bottom,
  );
  if (rows.length === 0) return null;

  return {
    excluded: new Set(rows),
    height: groups.scrollHeight - (rows[0].getBoundingClientRect().top - start),
  };
}

export async function captureDashboardThumbnail(
  geometry: Geometry,
  signal: AbortSignal,
  requireSource: () => void,
  freezeSource?: () => void,
) {
  const started = performance.now();
  let budget = 12;
  let sliceStarted = started;
  let longest: { name: string; ms: number } | undefined;
  let slices = 0;
  let maxSliceMs = 0;
  const overBudget: Record<string, number> = {};

  function record(name: string, ms: number) {
    if (!longest || ms > longest.ms) longest = { name, ms };
    if (ms > 12) {
      overBudget[name] = Math.max(overBudget[name] ?? 0, ms);
      budget = Math.max(4, budget / 2);
    }
    if (ms >= 50)
      throw new Error("A thumbnail operation exceeded the main-thread budget.");
  }

  function measure<T>(name: string, work: () => T): T {
    const start = performance.now();
    const result = work();
    record(name, performance.now() - start);
    return result;
  }

  async function yieldSlice() {
    const ms = performance.now() - sliceStarted;
    maxSliceMs = Math.max(maxSliceMs, ms);
    slices++;
    record("slice", ms);
    await nextFrame(signal);
    await yieldToBrowser(signal);
    requireSource();
    sliceStarted = performance.now();
  }

  async function serializeTile(svg: SVGSVGElement) {
    const serializer = new XMLSerializer();
    const parts: string[] = [];
    const marker = "<!--thumbnail content-->";

    async function append(node: Node) {
      if (performance.now() - sliceStarted >= budget) await yieldSlice();

      // Native SVG and small branches are cheap to serialize in one call.
      // Split large HTML subtrees to avoid one large computed-style string.
      const split =
        node instanceof Element &&
        (node === svg ||
          node.localName === "foreignObject" ||
          node instanceof HTMLElement) &&
        node.getElementsByTagName("*").length > 16;

      if (!split) {
        parts.push(
          measure("SVG serialization", () =>
            serializer.serializeToString(node),
          ),
        );
        return;
      }

      const shell = node.cloneNode(false);
      shell.appendChild(document.createComment("thumbnail content"));
      const xml = measure("SVG serialization", () =>
        serializer.serializeToString(shell),
      );
      const boundary = xml.indexOf(marker);
      parts.push(xml.slice(0, boundary));
      for (const child of node.childNodes) await append(child);
      parts.push(xml.slice(boundary + marker.length));
    }

    await append(svg);
    return measure("SVG assembly", () => parts.join(""));
  }

  async function waitFor<T>(name: string, work: () => Promise<T>) {
    const result = await measure(name, work);
    requireSource();
    sliceStarted = performance.now();
    return result;
  }

  try {
    requireSource();
    const canvas = document.createElement("canvas");
    canvas.width = width;
    canvas.height = height;
    const context = canvas.getContext("2d");
    if (!context) throw new Error("Canvas is unavailable.");

    const scale = width / geometry.width;
    context.fillStyle = geometry.background;
    context.fillRect(0, 0, width, height);

    for (const [index, tile] of geometry.tiles.entries()) {
      await yieldSlice();

      const labels: CSSStyleDeclaration[] = [];
      const clipped = measure("KPI scroll geometry", () =>
        clippedKpiRows(tile.node),
      );
      const options: Options = {
        includeStyleProperties: measure("style properties", getStyleProperties),
        filter(node) {
          if (!(node instanceof Element)) return true;
          if (node.matches(captureExcluded) || clipped?.excluded.has(node))
            return false;
          if (node instanceof SVGSVGElement) {
            for (const label of node.querySelectorAll("text"))
              labels.push(getComputedStyle(label));
          }
          return true;
        },
      };
      const { offset, defaultBorder } = measure("tile style", () => {
        const selected = tile.node.classList.contains("is-selected");
        const style = getComputedStyle(tile.node);
        return {
          offset: style.boxShadow === "none" || selected ? 0 : 24,
          defaultBorder: selected
            ? style.getPropertyValue("--dashboard-chart-border")
            : null,
        };
      });
      const bounds = {
        width: tile.width + offset * 2,
        height: Math.min(
          tile.height + offset * 2,
          height / scale - tile.y + offset,
        ),
      };

      const { clone, maxSliceMs: cloneMs } = await cloneInSlices(
        tile.node,
        options,
        yieldSlice,
        () => budget,
        (ms, svg) => record(svg ? "SVG clone" : "element clone", ms),
      );
      record("clone slice", cloneMs);
      requireSource();
      if (!clone) throw new Error("A thumbnail widget could not be cloned.");
      await yieldSlice();

      const fontEmbedCSS = await waitFor("font preparation", () =>
        getFontCss(clone),
      );
      await waitFor("font embedding", () =>
        embedWebFonts(clone, { ...options, fontEmbedCSS }),
      );
      await waitFor("asset embedding", () => embedImages(clone, options));
      await yieldSlice();

      const svg = measure("SVG styles and wrapper", () => {
        applyCaptureStyles(clone, labels);
        if (defaultBorder) {
          clone.style.borderColor = defaultBorder;
          clone.style.boxShadow = "none";
        }
        if (clipped) {
          const spacer = document.createElement("div");
          spacer.style.height = `${clipped.height}px`;
          clone.querySelector(".chart-group-kpis dl")?.append(spacer);
        }
        Object.assign(clone.style, {
          position: "absolute",
          inset: `${offset}px auto auto ${offset}px`,
          width: `${tile.width}px`,
          height: `${tile.height}px`,
          margin: "0",
          transform: "none",
          translate: "none",
        });
        const clip = document.createElement("div");
        Object.assign(clip.style, {
          position: "relative",
          width: `${bounds.width}px`,
          height: `${bounds.height}px`,
          overflow: "hidden",
        });
        clip.append(clone);
        return wrap(clip, bounds);
      });
      const xml = await serializeTile(svg);
      if (index === geometry.tiles.length - 1) freezeSource?.();
      await yieldSlice();

      const image = new Image();
      const clearImage = () => image.removeAttribute("src");
      signal.addEventListener("abort", clearImage, { once: true });
      try {
        image.src = measure(
          "SVG data URL",
          () => "data:image/svg+xml;charset=utf-8," + encodeURIComponent(xml),
        );
        await waitFor("SVG decode start", () => image.decode());
        await yieldSlice();
        measure("tile rasterization", () =>
          context.drawImage(
            image,
            (tile.x - offset) * scale,
            (tile.y - offset) * scale,
            bounds.width * scale,
            bounds.height * scale,
          ),
        );
      } finally {
        signal.removeEventListener("abort", clearImage);
        clearImage();
      }
    }

    await yieldSlice();
    const blob = await waitFor(
      "WebP encode start",
      () =>
        new Promise<Blob | null>((resolve) =>
          canvas.toBlob(resolve, "image/webp", quality),
        ),
    );
    if (
      !blob ||
      blob.type !== "image/webp" ||
      blob.size === 0 ||
      blob.size > maxBytes
    )
      throw new Error("The generated thumbnail is not a suitable WebP image.");

    const bitmap = await measure("WebP decode start", () =>
      createImageBitmap(blob),
    );
    try {
      requireSource();
      if (bitmap.width !== width || bitmap.height !== height)
        throw new Error("The generated thumbnail has unexpected dimensions.");
    } finally {
      bitmap.close();
    }

    return blob;
  } finally {
    performance.measure("dashboard-thumbnail:capture", {
      start: started,
      detail: {
        longest,
        slices,
        maxSliceMs,
        overBudget,
        capturedWidgets: geometry.tiles.length,
      },
    });
    performance.clearMeasures("dashboard-thumbnail:capture");
  }
}
