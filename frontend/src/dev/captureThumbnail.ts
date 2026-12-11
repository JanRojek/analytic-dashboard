import { observeCapture } from "./thumbnailMeasurements";
import { prepareThumbnailSnapshot } from "./thumbnailSnapshot";

const width = 960;
const height = 540;
const maxBytes = 512 * 1024;
const quality = 0.8;
const widgetSelector = ".canvas-chart.react-grid-item";

export const strategies = ["Baseline", "Canvas", "Widgets", "Sliced"] as const;
export type CaptureStrategy = (typeof strategies)[number];

export type ExperimentOptions = {
  noPruning?: boolean;
  freshFonts?: boolean;
  fullStyles?: boolean;
  useBlob?: boolean;
  idle?: boolean;
};

type Scheduler = {
  yield?: () => Promise<void>;
  postTask?: <T>(
    action: () => T,
    options: { priority: "background"; signal: AbortSignal },
  ) => Promise<T>;
};

const scheduler = (globalThis as { scheduler?: Scheduler }).scheduler;

async function yieldToBrowser(signal: AbortSignal, idle: boolean) {
  signal.throwIfAborted();
  if (idle && typeof window.requestIdleCallback === "function") {
    await new Promise<void>((resolve, reject) => {
      let idleId = window.requestIdleCallback(onIdle);
      function onIdle(deadline: IdleDeadline) {
        if (deadline.timeRemaining() < 12) {
          idleId = window.requestIdleCallback(onIdle);
          return;
        }
        signal.removeEventListener("abort", cancel);
        resolve();
      }
      function cancel() {
        window.cancelIdleCallback(idleId);
        reject(signal.reason);
      }
      signal.addEventListener("abort", cancel, { once: true });
    });
  } else if (idle && scheduler?.postTask) {
    await scheduler.postTask(() => undefined, {
      priority: "background",
      signal,
    });
  } else if (scheduler?.yield) {
    await scheduler.yield();
  } else {
    await new Promise<void>((resolve) => setTimeout(resolve, 0));
  }
  signal.throwIfAborted();
}

function nextFrame(signal: AbortSignal) {
  signal.throwIfAborted();
  return new Promise<void>((resolve, reject) => {
    const frame = requestAnimationFrame(() => {
      signal.removeEventListener("abort", cancel);
      resolve();
    });
    function cancel() {
      cancelAnimationFrame(frame);
      reject(signal.reason);
    }
    signal.addEventListener("abort", cancel, { once: true });
  });
}

export async function waitForCanvas(
  root: HTMLElement,
  widgetCount: number,
  signal: AbortSignal,
) {
  const fontsStarted = performance.now();
  await document.fonts.ready;
  const fontReadyMs = performance.now() - fontsStarted;
  let previous = "";
  let stableFrames = 0;
  const deadline = performance.now() + 5_000;

  while (performance.now() < deadline) {
    await nextFrame(signal);
    const nodes = [...root.querySelectorAll(widgetSelector)];
    const pending = [...root.querySelectorAll(".widget-loading")].some(
      (element) => element.textContent?.includes("Loading chart"),
    );
    if (
      nodes.length !== widgetCount ||
      pending ||
      root.querySelector(".error-state, .loading-state")
    ) {
      stableFrames = 0;
      continue;
    }
    const fingerprint = JSON.stringify(
      nodes.map((node) => [
        node.getAttribute("style"),
        ...[...node.querySelectorAll("svg")].map((svg) =>
          svg.getAttribute("viewBox"),
        ),
      ]),
    );
    stableFrames = fingerprint === previous ? stableFrames + 1 : 0;
    previous = fingerprint;
    if (stableFrames >= 3) return fontReadyMs;
  }
  throw new Error("The dashboard did not finish rendering.");
}

export async function captureThumbnail(
  root: HTMLElement,
  strategy: CaptureStrategy,
  signal: AbortSignal,
  experiment: ExperimentOptions = {},
  afterSnapshot?: () => void,
) {
  const geometryStarted = performance.now();
  const box = root.getBoundingClientRect();
  const viewport = { width: window.innerWidth, height: window.innerHeight };
  const scale = width / box.width;
  const cropHeight = Math.min(box.height, height / scale);
  const background = getComputedStyle(root).backgroundColor;
  const widgets = [...root.querySelectorAll<HTMLElement>(widgetSelector)];
  const visible = widgets.flatMap((node) => {
    const bounds = node.getBoundingClientRect();
    const x = bounds.left - box.left;
    const y = bounds.top - box.top;
    return x < box.width &&
      y < cropHeight &&
      bounds.right > box.left &&
      bounds.bottom > box.top
      ? [{ node, bounds, x, y }]
      : [];
  });
  const visibleNodes = new Set(visible.map(({ node }) => node as Element));

  function requireSource() {
    signal.throwIfAborted();
    if (
      !root.isConnected ||
      window.innerWidth !== viewport.width ||
      window.innerHeight !== viewport.height ||
      root.getBoundingClientRect().width !== box.width
    ) {
      throw new DOMException("The capture source changed.", "AbortError");
    }
  }

  requireSource();
  const geometryMs = performance.now() - geometryStarted;
  const measurement = observeCapture(geometryStarted);
  const canvas = document.createElement("canvas");
  canvas.width = width;
  canvas.height = height;
  const renderContext = canvas.getContext("2d");
  if (!renderContext) {
    measurement.dispose();
    throw new Error("Canvas 2D is unavailable.");
  }
  const context = renderContext;
  let visitedElements = 0;
  let serializedChars = 0;
  let maxPortionMs = 0;
  let maxCloneSliceMs = 0;
  let cloneSlices = 0;
  const tiled = strategy === "Widgets" || strategy === "Sliced";
  const skipPruning = !tiled && experiment.noPruning;

  async function draw(
    snapshot: Awaited<ReturnType<typeof prepareThumbnailSnapshot>>,
    x: number,
    y: number,
    rasterWidth: number,
    rasterHeight: number,
    onFrozen?: () => void,
  ) {
    visitedElements += snapshot.visitedElements;
    serializedChars += snapshot.serializedChars;
    maxCloneSliceMs = Math.max(maxCloneSliceMs, snapshot.maxSliceMs);
    cloneSlices += snapshot.slices;
    try {
      signal.throwIfAborted();
      if (onFrozen) {
        requireSource();
        onFrozen();
        await yieldToBrowser(signal, false);
      }
      const image = await measurement.measureAsync("decodeMs", async () => {
        const image = new Image();
        image.src = snapshot.url;
        await image.decode();
        return image;
      });
      signal.throwIfAborted();
      measurement.measure("composeMs", () =>
        context.drawImage(
          image,
          x * scale,
          y * scale,
          rasterWidth * scale,
          rasterHeight * scale,
        ),
      );
    } finally {
      if (experiment.useBlob) URL.revokeObjectURL(snapshot.url);
    }
  }

  try {
    await nextFrame(signal);
    const renderStarted = performance.now();
    measurement.measure("composeMs", () => {
      context.fillStyle = background;
      context.fillRect(0, 0, width, height);
    });

    if (tiled) {
      for (const { node, bounds, x, y } of visible) {
        await yieldToBrowser(signal, experiment.idle ?? false);
        requireSource();
        const started = performance.now();
        const offset = getComputedStyle(node).boxShadow === "none" ? 0 : 24;
        const clipped = {
          width: bounds.width + offset * 2,
          height: Math.min(bounds.height + offset * 2, cropHeight - y + offset),
        };
        const snapshot = await prepareThumbnailSnapshot(
          node,
          clipped,
          measurement,
          {
            ...experiment,
            baseline: false,
            tile: { offset, width: bounds.width, height: bounds.height },
            yieldClone:
              strategy === "Sliced"
                ? async () => {
                    await nextFrame(signal);
                    await yieldToBrowser(signal, false);
                    requireSource();
                  }
                : undefined,
          },
        );
        await draw(
          snapshot,
          x - offset,
          y - offset,
          clipped.width,
          clipped.height,
        );
        maxPortionMs = Math.max(maxPortionMs, performance.now() - started);
        requireSource();
      }
    } else {
      const snapshot = await prepareThumbnailSnapshot(
        root,
        { width: box.width, height: cropHeight },
        measurement,
        {
          ...experiment,
          baseline: strategy === "Baseline",
          backgroundColor: background,
          includeWidget: skipPruning
            ? undefined
            : strategy === "Baseline"
              ? (widget) =>
                  widget.getBoundingClientRect().top < box.top + cropHeight
              : (widget) => visibleNodes.has(widget),
        },
      );
      await draw(snapshot, 0, 0, box.width, cropHeight, afterSnapshot);
      maxPortionMs = performance.now() - renderStarted;
      if (!afterSnapshot) requireSource();
    }

    const renderMs = performance.now() - renderStarted;
    const blob = await measurement.measureAsync(
      "encodeMs",
      () =>
        new Promise<Blob | null>((resolve) =>
          canvas.toBlob(resolve, "image/webp", quality),
        ),
    );
    if (!blob) throw new Error("The browser could not encode the image.");
    if (!afterSnapshot) requireSource();
    signal.throwIfAborted();
    await nextFrame(signal);
    const timing = await measurement.finish();
    if (!afterSnapshot) requireSource();
    signal.throwIfAborted();

    return {
      strategy,
      renderMs,
      geometryMs,
      maxPortionMs,
      maxCloneSliceMs,
      cloneSlices,
      ...timing,
      blob,
      eligible: blob.type === "image/webp" && blob.size <= maxBytes,
      width,
      height,
      quality,
      sourceWidth: box.width,
      sourceHeight: box.height,
      cropHeight,
      widgetCount: widgets.length,
      capturedWidgets: skipPruning ? widgets.length : visible.length,
      visitedElements,
      serializedChars,
      scheduling: !tiled
        ? "single"
        : experiment.idle && typeof window.requestIdleCallback === "function"
          ? "idle"
          : experiment.idle && scheduler?.postTask
            ? "postTask"
            : scheduler?.yield
              ? "yield"
              : "timer",
    };
  } finally {
    measurement.dispose();
  }
}
