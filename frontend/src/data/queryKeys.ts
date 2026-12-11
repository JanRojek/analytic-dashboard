import type {
  DashboardListParams,
  DatasetQualityFilter,
  DatasetReadiness,
  DatasetSort,
  DatasetType,
  LastUpdatedRange,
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
      updated: readonly LastUpdatedRange[] = [],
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
        updated,
      ] as const,

    detail: (scope: string, datasetId: Id) =>
      ["dataset", scope, datasetId] as const,

    usageList: (scope: string) => ["dataset-usage", scope] as const,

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

    page: (
      scope: string,
      page: number,
      pageSize: number,
      {
        search = "",
        content = [],
        datasetIds = [],
        updated = [],
        sort = "LastUpdated",
      }: DashboardListParams = {},
    ) =>
      [
        "dashboards",
        scope,
        page,
        pageSize,
        search,
        content,
        datasetIds,
        updated,
        sort,
      ] as const,

    details: (scope: string) => ["dashboard", scope] as const,

    detail: (scope: string, dashboardId: Id) =>
      ["dashboard", scope, dashboardId] as const,

    widgets: (scope: string, dashboardId: Id) =>
      ["widgets", scope, dashboardId] as const,

    writeWidgets: (scope: string, dashboardId: Id) =>
      ["write-widgets", scope, dashboardId] as const,

    editorState: (scope: string, dashboardId: Id) =>
      ["dashboard-editor-state", scope, dashboardId] as const,

    thumbnail: (scope: string, dashboardId: string, publicationId: string) =>
      ["dashboard-thumbnail", scope, dashboardId, publicationId] as const,

    thumbnailWork: (scope: string, dashboardId: string) =>
      ["dashboard-thumbnail-work", scope, dashboardId] as const,

    missingThumbnail: (
      scope: string,
      dashboardId: string,
      publicationId: string,
    ) =>
      [
        "missing-dashboard-thumbnail",
        scope,
        dashboardId,
        publicationId,
      ] as const,

    widgetData: (scope: string, dashboardId: Id, widgetId: Id) =>
      ["widget-data", scope, dashboardId, widgetId] as const,
  },

  analytics: {
    chartData: (scope: string, datasetId: Id, config: unknown) =>
      ["chart-data", scope, datasetId, config] as const,
  },
} as const;
