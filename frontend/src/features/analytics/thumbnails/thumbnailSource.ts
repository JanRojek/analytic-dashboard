import type { QueryClient } from "@tanstack/react-query";

import { queryKeys } from "../../../data/queryKeys";
import type { QueryItem, Widget } from "../../../data/types";

const widgetSelector = ".canvas-chart.react-grid-item[data-layout-id]";

export const renderedChartResults = new WeakMap<HTMLElement, QueryItem[]>();

export function widgetChartKey(scope: string, widget: Widget) {
  return queryKeys.analytics.chartData(scope, widget.datasetId ?? undefined, {
    groupByColumn: widget.groupByColumn,
    measureColumn: widget.measureColumn,
    aggregation: widget.aggregation,
  });
}

export function matchesSavedWidgets(visible: Widget[], saved: Widget[]) {
  if (visible === saved) return true;
  if (visible.length !== saved.length) return false;

  const byId = new Map(saved.map((widget) => [widget.id, widget]));
  return visible.every((widget) => {
    const other = byId.get(widget.id);
    return (
      other &&
      widget.datasetId === other.datasetId &&
      widget.title === other.title &&
      widget.type === other.type &&
      widget.groupByColumn === other.groupByColumn &&
      widget.measureColumn === other.measureColumn &&
      widget.aggregation === other.aggregation &&
      widget.layout.x === other.layout.x &&
      widget.layout.y === other.layout.y &&
      widget.layout.width === other.layout.width &&
      widget.layout.height === other.layout.height
    );
  });
}

export function readThumbnailGeometry(root: HTMLElement, widgets: Widget[]) {
  const box = root.getBoundingClientRect();
  if (box.width <= 0 || box.height <= 0) return null;

  const cropHeight = Math.min(box.height, (box.width * 9) / 16);
  const nodes = [...root.querySelectorAll<HTMLElement>(widgetSelector)];
  const byId = new Map(widgets.map((widget) => [widget.id, widget]));
  if (nodes.length !== widgets.length) return null;

  const tiles = [];
  for (const node of nodes) {
    const widget = byId.get(node.dataset.layoutId ?? "");
    if (!widget) return null;
    byId.delete(widget.id);

    const bounds = node.getBoundingClientRect();
    const x = bounds.left - box.left;
    const y = bounds.top - box.top;
    if (
      x + bounds.width <= 0 ||
      y + bounds.height <= 0 ||
      x >= box.width ||
      y >= cropHeight
    )
      continue;

    if (
      bounds.width <= 0 ||
      bounds.height <= 0 ||
      node.querySelector("[data-chart-unmeasured]")
    )
      return null;

    tiles.push({
      node,
      widget,
      x,
      y,
      width: bounds.width,
      height: bounds.height,
    });
  }
  if (tiles.length === 0) return null;

  const paper = root.closest(".dashboard-paper");
  const background = paper
    ? getComputedStyle(paper).backgroundColor
    : "#ffffff";
  return { width: box.width, height: box.height, background, tiles };
}

export function readThumbnailResults(
  tiles: NonNullable<ReturnType<typeof readThumbnailGeometry>>["tiles"],
  queryClient: QueryClient,
  scope: string,
) {
  const results: {
    key: ReturnType<typeof widgetChartKey>;
    data: QueryItem[];
  }[] = [];
  for (const { widget, node } of tiles) {
    if (!widget.datasetId) continue;

    const marker = node.querySelector<HTMLElement>("[data-thumbnail-result]");
    const key = widgetChartKey(scope, widget);
    const state = queryClient.getQueryState<QueryItem[]>(key);
    if (
      !marker ||
      state?.status !== "success" ||
      state.fetchStatus !== "idle" ||
      state.isInvalidated ||
      !state.data ||
      renderedChartResults.get(marker) !== state.data
    )
      return null;

    results.push({ key, data: state.data });
  }
  return results;
}
