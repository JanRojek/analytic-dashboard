import type { DatasetQualityFilter, DatasetReadiness } from "../../data/types";

export const statusLabels = {
  Ready: "Ready",
  Pending: "Pending",
  Importing: "Importing",
  Failed: "Failed",
  Unknown: "Unknown",
} satisfies Record<DatasetReadiness, string>;

export const qualityLabels = {
  HasIssues: "Has issues",
  NoIssues: "No missing values",
  NotAssessed: "Not assessed",
} satisfies Record<DatasetQualityFilter, string>;
