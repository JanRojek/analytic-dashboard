import type {
  DashboardWidgetUpdate,
  DataAdapter,
  Widget,
  WidgetInput,
  WidgetLayout,
} from "../../data/types.ts";

import { nextWidgetLayout } from "./widgetPlacement.ts";

function toWidgetUpdate(widget: Widget): DashboardWidgetUpdate {
  return {
    widgetId: widget.id,
    datasetId: widget.datasetId,
    type: widget.type,
    title: widget.title,
    groupByColumn: widget.groupByColumn,
    measureColumn: widget.measureColumn,
    aggregation: widget.aggregation,
    layout: { ...widget.layout },
  };
}

export async function appendChartToDashboard(
  adapter: DataAdapter,
  projectId: string,
  dashboardId: string,
  input: WidgetInput,
  options: { widgetId?: string; layout?: WidgetLayout } = {},
) {
  const snapshot = await adapter.getDashboardEditorState(
    projectId,
    dashboardId,
  );

  const updates: DashboardWidgetUpdate[] = [
    ...snapshot.widgets.map(toWidgetUpdate),
    {
      widgetId: options.widgetId ?? crypto.randomUUID(),
      ...input,
      layout: options.layout ?? nextWidgetLayout(snapshot.widgets),
    },
  ];

  return adapter.updateDashboardWidgets(
    projectId,
    dashboardId,
    updates,
    snapshot.dashboard.revision,
  );
}
