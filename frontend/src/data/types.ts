import type { ImportSessions } from "./importSessions";

export type DataMode = "demo" | "api";
export type Aggregation = "Sum" | "Average" | "Min" | "Max" | "Count";
export type WidgetType = "Kpi" | "BarChart" | "LineChart" | "PieChart";

export interface User {
  id: string;
  email: string;
  displayName: string;
  createdAtUtc: string;
}
export interface DatasetVersion {
  id: string;
  versionNumber: number;
  originalFileName: string;
  rowCount: number;
  columnCount: number;
}

export type ImportJobStatus = "Pending" | "Running" | "Completed" | "Failed";

export interface ImportStatus {
  importJobId: string;
  datasetVersionId: string;
  status: ImportJobStatus;
  createdAtUtc: string;
  startedAtUtc: string | null;
  completedAtUtc: string | null;
  errorMessage: string | null;
}

export interface PaginationParams {
  page?: number;
  pageSize?: number;
}

export type DatasetReadiness =
  "Unknown" | "Pending" | "Importing" | "Ready" | "Failed";

export type DatasetQualityFilter = "HasIssues" | "NoIssues" | "NotAssessed";

export type LastUpdatedRange = "Last7Days" | "Days8To30" | "OlderThan30Days";

export type DatasetSort =
  | "LastUpdated"
  | "Newest"
  | "Oldest"
  | "NameAscending"
  | "NameDescending"
  | "MostRows"
  | "FewestRows"
  | "MostIssues";

export type DatasetType = "Original" | "Prepared";
export type ImportSourceFormat = "CSV" | "TSV" | "XLSX";

export interface DatasetListParams extends PaginationParams {
  datasetType?: DatasetType | "All";
  search?: string;
  readyOnly?: boolean;
  statuses?: readonly DatasetReadiness[];
  quality?: readonly DatasetQualityFilter[];
  updated?: readonly LastUpdatedRange[];
  sort?: DatasetSort;
}

export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

export interface Dataset {
  id: string;
  name: string;
  createdAtUtc: string;
  currentVersion: DatasetVersion | null;
}
export interface DatasetDetails extends Dataset {
  lastUpdatedAtUtc: string | null;
  currentVersion:
    | (DatasetVersion & {
        sourceFileSizeBytes: number | null;
        parquetFileSizeBytes: number | null;
      })
    | null;
}

export type DatasetUsageDashboard = Pick<DashboardListItem, "id" | "name">;

export interface DatasetListItem extends Dataset {
  lastUpdatedAtUtc: string | null;
  sourceFormat: ImportSourceFormat | null;
  datasetType: DatasetType;
  status: DatasetReadiness;
  latestImportStatus: ImportJobStatus | null;
  qualityIssueCount: number | null;
}

export interface ColumnProfile {
  name: string;
  type: "number" | "date" | "text";
  nullCount: number;
  min: string | null;
  max: string | null;
  avg: number | null;
  avgIsApproximate?: boolean;
  avgExactValue?: string | null;
  avgError?: string | null;
}
export type DataRow = Record<string, string | null>;

export interface DatasetRowsPage {
  items: DataRow[];
  page: number;
  pageSize: number;
  totalRows: number;
  totalPages: number;
}

export interface DatasetProfile {
  id: string;
  name: string;
  originalFileName: string;
  rowCount: number;
  columnCount: number;
  columns: ColumnProfile[];
  previewRows: DataRow[];
}
export type DashboardContentFilter = "Empty" | "ContainsWidgets";

export type DashboardSort =
  | "LastUpdated"
  | "Newest"
  | "Oldest"
  | "NameAscending"
  | "NameDescending"
  | "MostWidgets"
  | "FewestWidgets";

export interface DashboardListParams extends PaginationParams {
  search?: string;
  content?: readonly DashboardContentFilter[];
  datasetIds?: readonly string[];
  updated?: readonly LastUpdatedRange[];
  sort?: DashboardSort;
}

export interface DashboardListItem {
  id: string;
  name: string;
  createdAtUtc: string;
  lastUpdatedAtUtc: string | null;
  widgetCount: number;
  visualRevision: number;
  thumbnailPublicationId: string | null;
}

export interface Dashboard extends Pick<
  DashboardListItem,
  "id" | "name" | "createdAtUtc"
> {
  revision: number;
}

export interface DashboardDetails extends Dashboard {
  lastUpdatedAtUtc: string | null;
  widgetCount: number;
  datasets: DashboardDataset[];
}

export interface DashboardDataset {
  id: string;
  name: string;
  datasetType: DatasetType;
  sourceFormat: ImportSourceFormat | null;
}

export type EditorDashboard = Pick<Dashboard, "id" | "name" | "revision"> & {
  visualRevision: number;
  thumbnailPublicationId: string | null;
};

export interface DashboardEditorState {
  dashboard: EditorDashboard;
  widgets: Widget[];
}

export interface UpdateDashboardWidgetsResponse {
  revision: number;
  visualRevision: number;
  thumbnailPublicationId: string | null;
}
export interface QueryConfig {
  groupByColumn: string;
  measureColumn: string;
  aggregation: Aggregation;
}
export interface QueryItem {
  label: string | null;
  value: number;
  exactValue?: string | null;
  isApproximate?: boolean;
}
export interface WidgetInput extends QueryConfig {
  datasetId: string;
  type: WidgetType;
  title: string;
}

export interface Widget extends Omit<WidgetInput, "datasetId"> {
  id: string;
  dashboardId: string;
  datasetId: string | null;
  createdAtUtc: string;
  layout: WidgetLayout;
}

export interface WidgetLayout {
  x: number;
  y: number;
  width: number;
  height: number;
}

export interface DashboardWidgetUpdate extends Omit<WidgetInput, "datasetId"> {
  widgetId: string;
  datasetId: string | null;
  layout: WidgetLayout;
}

export interface TransformStep {
  id: string;
  kind: "trim" | "fill" | "drop-empty" | "deduplicate";
  column: string;
  value?: string;
}

export interface DataAdapter {
  listDatasets(
    params?: DatasetListParams,
  ): Promise<PagedResult<DatasetListItem>>;
  getDataset(datasetId: string): Promise<DatasetDetails>;
  renameDataset(datasetId: string, name: string): Promise<void>;
  getDatasetUsage(datasetId: string): Promise<DatasetUsageDashboard[]>;
  getImportStatus(datasetId: string): Promise<ImportStatus | null>;
  getProfile(datasetId: string): Promise<DatasetProfile>;
  getDatasetRows(
    datasetId: string,
    page: number,
    pageSize: number,
  ): Promise<DatasetRowsPage>;
  importSessions: ImportSessions;
  deleteDataset(datasetId: string): Promise<void>;
  query(datasetId: string, config: QueryConfig): Promise<QueryItem[]>;
  listDashboards(
    params?: DashboardListParams,
    signal?: AbortSignal,
  ): Promise<PagedResult<DashboardListItem>>;
  getDashboard(dashboardId: string): Promise<DashboardDetails>;
  getDashboardEditorState(
    dashboardId: string,
    signal?: AbortSignal,
  ): Promise<DashboardEditorState>;
  getDashboardThumbnail(
    dashboardId: string,
    publicationId?: string,
    options?: Pick<RequestInit, "signal" | "priority">,
  ): Promise<Blob>;
  publishDashboardThumbnail(
    dashboardId: string,
    image: Blob,
    condition: {
      visualRevision: number;
      previousPublicationId: string | null;
    },
  ): Promise<{ publicationId: string }>;
  createDashboard(name: string): Promise<{ id: string }>;
  renameDashboard(dashboardId: string, name: string): Promise<void>;
  duplicateDashboard(
    dashboardId: string,
    name: string,
  ): Promise<{ id: string }>;
  deleteDashboard(dashboardId: string): Promise<void>;
  listWidgets(dashboardId: string): Promise<Widget[]>;
  widgetData(dashboardId: string, widgetId: string): Promise<QueryItem[]>;
  updateDashboardWidgets(
    dashboardId: string,
    updates: DashboardWidgetUpdate[],
    expectedRevision: number,
  ): Promise<UpdateDashboardWidgetsResponse>;
}
