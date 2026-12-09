import type { DatasetListItem } from "../../data/types.ts";

export type DatasetAction = "rename" | "details" | "delete" | "import-error";

export function hasActiveImport(dataset: DatasetListItem) {
  return (
    dataset.status === "Pending" ||
    dataset.status === "Importing" ||
    dataset.latestImportStatus === "Pending" ||
    dataset.latestImportStatus === "Running"
  );
}

export function datasetWorkspacePath(datasetId: string) {
  return "/data/" + encodeURIComponent(datasetId);
}
