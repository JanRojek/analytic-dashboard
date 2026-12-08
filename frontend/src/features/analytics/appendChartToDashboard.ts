import type {
  DashboardWidgetUpdate,
  DataAdapter,
  Widget,
  WidgetInput,
  WidgetLayout,
} from "../../data/types.ts";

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
  dashboardId: string,
  input: WidgetInput,
  options: { widgetId: string; layout: WidgetLayout },
) {
  const snapshot = await adapter.getDashboardEditorState(dashboardId);

  const updates: DashboardWidgetUpdate[] = [
    ...snapshot.widgets.map(toWidgetUpdate),
    {
      widgetId: options.widgetId,
      ...input,
      layout: options.layout,
    },
  ];

  return adapter.updateDashboardWidgets(
    dashboardId,
    updates,
    snapshot.dashboard.revision,
  );
}
