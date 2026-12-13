import { queryKeys } from "../../../data/queryKeys";
import type {
  DashboardEditorState,
  EditorDashboard,
  QueryItem,
  Widget,
} from "../../../data/types";

import { nextFrame } from "./thumbnailScheduling";
import {
  releasePreviousSource,
  matchesThumbnailSnapshot,
  canReusePublication,
  renderAndPublish,
  runCapture,
  type ThumbnailContext,
} from "./thumbnailWork";
import type { QueryClient } from "@tanstack/react-query";
import { calcGridItemPosition } from "react-grid-layout/core";
import {
  DASHBOARD_GRID_COLUMNS,
  DASHBOARD_GRID_ROW_HEIGHT,
  DASHBOARD_GRID_GAP as gap,
  DASHBOARD_GRID_PADDING as padding,
} from "../../../data/dashboardGrid";

import { matchesSavedWidgets } from "../editor/editorSnapshot";
import { readThumbnailGeometry, readThumbnailResults } from "./thumbnailSource";

// Dense (12 tiles) used ~625 elements. Bound the synchronous copy including
// text nodes, not just the number of widgets or the WebP output size.
const maxNodes = 3000;
const unsupported =
  "script,style,link,img,picture,video,audio,source,canvas,iframe,object,embed,form,input,textarea,select,a,foreignObject,animate,animateTransform,set,image,use,[autofocus],[contenteditable],[src],[href],[style*='url(']";

export function tilePosition({ layout }: Widget, width: number) {
  return calcGridItemPosition(
    {
      containerWidth: Math.round(width),
      cols: DASHBOARD_GRID_COLUMNS,
      rowHeight: DASHBOARD_GRID_ROW_HEIGHT,
      margin: [gap, gap],
      containerPadding: [padding, padding],
      maxRows: Infinity,
    },
    layout.x,
    layout.y,
    layout.width,
    layout.height,
  );
}

export function copyThumbnailSource(
  canvas: HTMLElement,
  widgets: Widget[],
  client: QueryClient,
  scope: string,
) {
  if (
    document.visibilityState !== "visible" ||
    document.fonts.status !== "loaded" ||
    document.body.classList.contains("aperture-canvas-interacting")
  )
    return null;
  const original = readThumbnailGeometry(canvas, widgets, tilePosition);
  if (!original) return null;
  const results = readThumbnailResults(original.tiles, client, scope);
  if (!results) return null;
  let remaining = maxNodes;
  for (const { node } of original.tiles) {
    if (node.querySelector(unsupported)) return null;
    const walker = document.createTreeWalker(node, NodeFilter.SHOW_ALL);
    do {
      if (--remaining < 0) return null;
    } while (walker.nextNode());
  }
  releasePreviousSource();
  const host = document.createElement("div");
  host.inert = true;
  host.setAttribute("aria-hidden", "true");
  host.className = "dashboard-thumbnail-source";
  const size = { width: original.width + "px", height: original.height + "px" };
  Object.assign(host.style, size, {
    position: "fixed",
    top: "0",
    left: "0",
    overflow: "hidden",
    opacity: "0",
    pointerEvents: "none",
    contain: "layout paint",
    zIndex: "-1",
  });
  const chain: HTMLElement[] = [];
  for (
    let a = original.tiles[0].node.parentElement;
    a && a !== document.body;
    a = a.parentElement
  ) {
    chain.unshift(a);
    if (a.matches(".dashboard-workspace")) break;
  }
  let parent: HTMLElement = host;
  for (const ancestor of chain) {
    const shell = ancestor.cloneNode(false) as HTMLElement;
    shell.removeAttribute("id");
    shell.removeAttribute("tabindex");
    Object.assign(shell.style, size, {
      display: "block",
      boxSizing: "border-box",
      margin: "0",
      border: "0",
      padding: "0",
      overflow: "visible",
      maxWidth: "none",
      minWidth: "0",
      transform: "none",
      position: "relative",
    });
    parent.append(shell);
    parent = shell;
  }
  const geometry = {
    ...original,
    tiles: original.tiles.map((tile) => {
      const node = tile.node.cloneNode(true) as HTMLElement;
      // The inline RGL transform is the destination. Never copy an interpolated
      // transform or size from a live transition. Validate the clone against RGL.
      node.style.transition = "none";
      node.style.animation = "none";
      parent.append(node);
      return { ...tile, node };
    }),
  };
  return new PassiveThumbnail(host, parent, geometry, results);
}

type Geometry = NonNullable<ReturnType<typeof readThumbnailGeometry>>;
type Results = NonNullable<ReturnType<typeof readThumbnailResults>>;

export class PassiveThumbnail {
  readonly geometry: Geometry;
  readonly results: Results;
  private dom?: { host: HTMLElement; parent: HTMLElement };
  private viewport = [innerWidth, innerHeight];
  private observer?: MutationObserver;

  constructor(
    host: HTMLElement,
    parent: HTMLElement,
    geometry: Geometry,
    results: Results,
  ) {
    this.dom = { host, parent };
    this.geometry = geometry;
    this.results = results;
  }
  mount(cancel: () => void) {
    if (!this.dom) throw Error("Thumbnail source released");
    const { host } = this.dom;
    // The live workspace must have left the document first. Keep local SVG
    // fragment references intact and never introduce an ambiguous id.
    const ids = new Set<string>();
    for (const { id } of host.querySelectorAll("[id]")) {
      if (!id) continue;
      if (ids.has(id) || document.getElementById(id))
        throw Error("Duplicate thumbnail id");
      ids.add(id);
    }
    this.observer = new MutationObserver(cancel);
    this.observer.observe(host, {
      subtree: true,
      attributes: true,
      childList: true,
      characterData: true,
    });
    document.body.append(host);
  }
  validate() {
    if (!this.dom) throw Error("Thumbnail source released");
    const { host, parent } = this.dom;
    if (
      !host.isConnected ||
      this.observer?.takeRecords().length ||
      document.fonts.status !== "loaded" ||
      innerWidth !== this.viewport[0] ||
      innerHeight !== this.viewport[1]
    )
      throw Error("Thumbnail source changed");
    const paper = host.querySelector(".dashboard-paper");
    if (
      paper &&
      getComputedStyle(paper).backgroundColor !== this.geometry.background
    )
      throw Error("Thumbnail background changed");
    const origin = parent.getBoundingClientRect();
    for (const tile of this.geometry.tiles) {
      const rect = tile.node.getBoundingClientRect();
      if (
        rect.x !== origin.x + tile.x ||
        rect.y !== origin.y + tile.y ||
        rect.width !== tile.width ||
        rect.height !== tile.height
      )
        throw Error("Unconfirmed grid position");
      // A resize can finish before Chart's ResizeObserver has committed the
      // next SVG. Its viewBox must correspond to this exact plot size.
      const svg = tile.node.querySelector<SVGSVGElement>(
        ".chart-cartesian > svg",
      );
      if (svg) {
        const box = svg.getBoundingClientRect();
        const view = svg.viewBox.baseVal;
        if (
          view.width !== Math.max(260, Math.round(box.width)) ||
          view.height !== Math.max(100, Math.round(box.height))
        )
          throw Error("Pending chart resize");
      }
    }
  }
  dispose() {
    this.observer?.disconnect();
    this.observer = undefined;
    this.dom?.host.remove();
    this.dom = undefined;
    this.geometry.tiles.length = 0;
  }
}

export function observeThumbnailAppearance(cancel: () => void) {
  const observer = new MutationObserver((records) => {
    // Removing an absent class can emit a record without changing its value.
    // Comparing every old value also catches a change reverted in the same batch.
    if (
      records.some(
        ({ target, attributeName, oldValue }) =>
          attributeName !== null &&
          (target as Element).getAttribute(attributeName) !== oldValue,
      )
    )
      cancel();
  });
  for (const node of [document.documentElement, document.body])
    observer.observe(node, {
      attributes: true,
      attributeOldValue: true,
      attributeFilter: ["class", "style", "data-mantine-color-scheme"],
    });
  return observer;
}

export function finishThumbnail(
  context: ThumbnailContext,
  dashboard: EditorDashboard,
  target: Widget[],
  copy: PassiveThumbnail,
  saved: Promise<DashboardEditorState | null>,
  removed: Promise<void>,
) {
  const { client, scope, id } = context;
  const controller = new AbortController();
  const { signal } = controller;
  const cancel = () => controller.abort();
  const theme = observeThumbnailAppearance(cancel);
  window.addEventListener("resize", cancel);
  document.fonts.addEventListener("loading", cancel);
  // Enough for two consecutive slow saves and a throttled capture, never
  // retain a visual tree through the full transport timeout.
  const timer = setTimeout(cancel, 12_000);
  function release() {
    clearTimeout(timer);
    theme.disconnect();
    document.fonts.removeEventListener("loading", cancel);
    window.removeEventListener("resize", cancel);
    copy.dispose();
  }
  signal.addEventListener("abort", release, { once: true });
  const ready = Promise.all([saved, removed]);
  let stopWaiting: () => void;
  void runCapture(context, controller, dashboard, true, async (op) => {
    // Only the wait for input may be abandoned. Once the renderer runs its
    // promise retains the slot through cancellation, including native work.
    const stopped = new Promise<null>((resolve) => {
      stopWaiting = () => resolve(null);
      signal.addEventListener("abort", stopWaiting, { once: true });
    });
    const input = await Promise.race([ready, stopped]);
    const confirmed = input?.[0];
    if (
      !confirmed ||
      canReusePublication(context, confirmed.dashboard) ||
      !matchesSavedWidgets(target, confirmed.widgets)
    )
      return;
    const editorKey = queryKeys.dashboards.editorState(scope, id);
    // Preview mounts with a fresh editor-state request. It can replace the
    // optimistic cache object (e.g. creation timestamps), even for the same
    // confirmed content. Pin the reference before capture, never mid-capture.
    await nextFrame(signal);
    const query = client
      .getQueryCache()
      .find({ queryKey: editorKey, exact: true });
    if (query?.state.fetchStatus === "fetching" && query.promise)
      await Promise.race([query.promise, stopped]);
    signal.throwIfAborted();
    const snapshot = client.getQueryData<DashboardEditorState>(editorKey);
    if (!snapshot || !matchesThumbnailSnapshot(confirmed, snapshot)) return;
    function check() {
      signal.throwIfAborted();
      const entry = client.getQueryState<DashboardEditorState>(editorKey);
      if (
        !entry ||
        entry.status !== "success" ||
        entry.fetchStatus !== "idle" ||
        entry.isInvalidated ||
        entry.data !== snapshot ||
        document.visibilityState !== "visible" ||
        client.isMutating({
          mutationKey: queryKeys.dashboards.writeWidgets(scope, id),
          exact: true,
        }) ||
        copy.results.some(({ key, data }) => {
          const state = client.getQueryState<QueryItem[]>(key);
          return (
            !state ||
            state.status !== "success" ||
            state.fetchStatus !== "idle" ||
            state.isInvalidated ||
            state.data !== data
          );
        })
      )
        throw Error("Stale thumbnail snapshot");
    }
    check();
    copy.mount(cancel);
    await nextFrame(signal);
    copy.validate();
    await renderAndPublish(
      context,
      op,
      snapshot,
      copy.geometry,
      true,
      check,
      () => {
        copy.validate();
        release();
      },
    );
  })
    .catch(() => {
      /* The dashboard remains usable without a preview. */
    })
    .finally(() => {
      if (stopWaiting) signal.removeEventListener("abort", stopWaiting);
      signal.removeEventListener("abort", release);
      release();
    });
}
