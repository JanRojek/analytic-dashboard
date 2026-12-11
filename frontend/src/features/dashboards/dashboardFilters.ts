import type {
  DashboardContentFilter,
  LastUpdatedRange,
} from "../../data/types";

export const dashboardContentLabels: Record<DashboardContentFilter, string> = {
  Empty: "Empty dashboards",
  ContainsWidgets: "Contains widgets",
};

export type DashboardFilters = {
  content: DashboardContentFilter[];
  datasetIds: string[];
  updated: LastUpdatedRange[];
};

export const emptyDashboardFilters: DashboardFilters = {
  content: [],
  datasetIds: [],
  updated: [],
};
