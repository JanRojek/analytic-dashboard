import type {
  DatasetQualityFilter,
  DatasetReadiness,
  DatasetSort,
  DatasetType,
} from "./types.ts";

type Id = string | number | undefined;

export const queryKeys = {
  datasets: {
    list: (scope: string) => ["datasets", scope] as const,

    page: (
      scope: string,
      page: number,
      pageSize: number,
      search = "",
      readyOnly = false,
      statuses: readonly DatasetReadiness[] = [],
      sort: DatasetSort = "Newest",
      quality: readonly DatasetQualityFilter[] = [],
      datasetType: DatasetType | "All" = "All",
    ) =>
      [
        "datasets",
        scope,
        page,
        pageSize,
        search,
        readyOnly,
        statuses,
        sort,
        quality,
        datasetType,
      ] as const,

    summary: (scope: string) => ["datasets", scope, "summary"] as const,

    detail: (scope: string, datasetId: Id) =>
      ["dataset", scope, datasetId] as const,

    usage: (scope: string, datasetId: Id) =>
      ["dataset-usage", scope, datasetId] as const,

    importStatus: (scope: string, datasetId: Id) =>
      ["import-status", scope, datasetId] as const,

    profile: (scope: string, datasetId: Id) =>
      ["profile", scope, datasetId] as const,

    rows: (scope: string, datasetId: Id, page: number, pageSize: number) =>
      ["dataset-rows", scope, datasetId, page, pageSize] as const,

    preparedPreview: (scope: string, datasetId: Id, steps: unknown) =>
      ["prepared-preview", scope, datasetId, steps] as const,
  },

  dashboards: {
    list: (scope: string) => ["dashboards", scope] as const,

    page: (scope: string, page: number, pageSize: number) =>
      ["dashboards", scope, page, pageSize] as const,

    detail: (scope: string, dashboardId: Id) =>
      ["dashboard", scope, dashboardId] as const,

    widgets: (scope: string, dashboardId: Id) =>
      ["widgets", scope, dashboardId] as const,

    editorState: (scope: string, dashboardId: Id) =>
      ["dashboard-editor-state", scope, dashboardId] as const,

    widgetData: (scope: string, dashboardId: Id, widgetId: Id) =>
      ["widget-data", scope, dashboardId, widgetId] as const,
  },

  analytics: {
    chartData: (scope: string, datasetId: Id, config: unknown) =>
      ["chart-data", scope, datasetId, config] as const,
  },
} as const;
