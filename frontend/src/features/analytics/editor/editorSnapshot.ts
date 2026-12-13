import {
  resolveGridGeometry,
  toWidgetLayout,
} from "../../../data/dashboardGrid";
import type { DashboardWidgetUpdate, Widget } from "../../../data/types";
import type { EditorDocument } from "../../../mocks/editor";

import { orderedWidgets } from "../dashboardUtils";
import { aggregations, chartTypes } from "../chartConfig";
import type { EditorSnapshot } from "./editorState";

export function createEditorSnapshot(
  sourceWidgets: Widget[],
  document: EditorDocument,
): EditorSnapshot {
  const widgets = orderedWidgets(sourceWidgets, document);

  const geometry = resolveGridGeometry(
    document.gridLayout ?? {},
    widgets.map((widget) => widget.id),
  );

  return {
    widgets: widgets.map((widget) => ({
      ...widget,
      layout: toWidgetLayout(geometry[widget.id]),
    })),
  };
}

// PostgreSQL stores the validated .NET values. Unicode White_Space matches
// String.Trim, including U+0085 and excluding the JavaScript-only U+FEFF.
const surroundingWhitespace = /^\p{White_Space}+|\p{White_Space}+$/gu;
const guid = /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;

function canonicalId(id: string) {
  return guid.test(id) ? id.toLowerCase() : id;
}

export function trimWidgetText(text: string) {
  return text.replace(surroundingWhitespace, "");
}

function canonicalType(type: Widget["type"]) {
  return (
    chartTypes.find(({ value }) => value.toLowerCase() === type.toLowerCase())
      ?.value ?? type
  );
}

function canonicalAggregation(aggregation: Widget["aggregation"]) {
  const name = trimWidgetText(aggregation).toLowerCase();
  return (
    aggregations.find((value) => value.toLowerCase() === name) ?? aggregation
  );
}

export function canonicalWidget(widget: Widget): Widget {
  return {
    ...widget,
    id: canonicalId(widget.id),
    datasetId: widget.datasetId === null ? null : canonicalId(widget.datasetId),
    type: canonicalType(widget.type),
    title: trimWidgetText(widget.title),
    aggregation: canonicalAggregation(widget.aggregation),
    groupByColumn: trimWidgetText(widget.groupByColumn),
    measureColumn: trimWidgetText(widget.measureColumn),
    layout: { ...widget.layout },
  };
}

export function matchesSavedWidgets(visible: Widget[], saved: Widget[]) {
  if (visible === saved) return true;
  if (visible.length !== saved.length) return false;

  const byId = new Map(saved.map((widget) => [canonicalId(widget.id), widget]));
  return visible.every((widget) => {
    const id = canonicalId(widget.id);
    const other = byId.get(id);
    byId.delete(id);
    return (
      other &&
      (widget.datasetId === other.datasetId ||
        (widget.datasetId !== null &&
          other.datasetId !== null &&
          canonicalId(widget.datasetId) === canonicalId(other.datasetId))) &&
      trimWidgetText(widget.title) === trimWidgetText(other.title) &&
      canonicalType(widget.type) === canonicalType(other.type) &&
      trimWidgetText(widget.groupByColumn) ===
        trimWidgetText(other.groupByColumn) &&
      trimWidgetText(widget.measureColumn) ===
        trimWidgetText(other.measureColumn) &&
      canonicalAggregation(widget.aggregation) ===
        canonicalAggregation(other.aggregation) &&
      widget.layout.x === other.layout.x &&
      widget.layout.y === other.layout.y &&
      widget.layout.width === other.layout.width &&
      widget.layout.height === other.layout.height
    );
  });
}

export function toDashboardWidgetUpdates(
  snapshot: EditorSnapshot,
): DashboardWidgetUpdate[] {
  return snapshot.widgets.map((input) => {
    const {
      id,
      datasetId,
      type,
      title,
      groupByColumn,
      measureColumn,
      aggregation,
      layout,
    } = canonicalWidget(input);
    return {
      widgetId: id,
      datasetId,
      type,
      title,
      groupByColumn,
      measureColumn,
      aggregation,
      layout,
    };
  });
}
