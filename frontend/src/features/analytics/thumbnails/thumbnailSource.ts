import type { QueryClient } from "@tanstack/react-query";

import { queryKeys } from "../../../data/queryKeys";
import type { QueryItem, Widget } from "../../../data/types";
import { canonicalWidget, trimWidgetText } from "../editor/editorSnapshot";

const widgetSelector = ".canvas-chart.react-grid-item[data-layout-id]";

export const renderedChartResults = new WeakMap<HTMLElement, QueryItem[]>();

export function widgetChartKey(scope: string, widget: Widget) {
  const { datasetId, groupByColumn, measureColumn, aggregation } =
    canonicalWidget(widget);
  return queryKeys.analytics.chartData(scope, datasetId ?? undefined, {
    groupByColumn,
    measureColumn,
    aggregation,
  });
}

function showsSavedTitle(node: HTMLElement, title: string) {
  const heading = node.querySelector("h2");
  if (!heading) return false;
  const text = heading.textContent ?? "";
  const expected = trimWidgetText(title);
  if (text === expected) return true;
  // Only ignore edge characters CSS actually collapses in this heading.
  return (
    text.replace(/^[\t\n\f\r ]+|[\t\n\f\r ]+$/g, "") === expected &&
    ["normal", "nowrap"].includes(getComputedStyle(heading).whiteSpace)
  );
}

export function readThumbnailGeometry(
  root: HTMLElement,
  widgets: Widget[],
  targetBounds?: (
    widget: Widget,
    width: number,
  ) => { left: number; top: number; width: number; height: number },
) {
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

    const bounds = targetBounds
      ? targetBounds(widget, box.width)
      : node.getBoundingClientRect();
    const x = targetBounds ? bounds.left : bounds.left - box.left;
    const y = targetBounds ? bounds.top : bounds.top - box.top;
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
      node.querySelector("[data-chart-unmeasured]") ||
      !showsSavedTitle(node, widget.title)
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
