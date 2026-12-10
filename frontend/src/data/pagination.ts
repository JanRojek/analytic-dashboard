import type {
  DashboardListParams,
  DatasetListParams,
  PaginationParams,
} from "./types.ts";

export const DEFAULT_PAGE_SIZE = 25;
export const MAX_PAGE_SIZE = 100;
export const COLLECTION_PAGE_SIZES = [10, 25, 50, 100];

export function normalizePagination({
  page = 1,
  pageSize = DEFAULT_PAGE_SIZE,
}: PaginationParams = {}): Required<PaginationParams> {
  return {
    page:
      Number.isInteger(page) && page > 0 && page <= 2_147_483_647 ? page : 1,
    pageSize:
      Number.isInteger(pageSize) && pageSize > 0 && pageSize <= MAX_PAGE_SIZE
        ? pageSize
        : DEFAULT_PAGE_SIZE,
  };
}

export function normalizeDatasetListParams(
  params: DatasetListParams = {},
): Required<DatasetListParams> {
  return {
    ...normalizePagination(params),
    datasetType: params.datasetType ?? "All",
    search: params.search?.trim() ?? "",
    readyOnly: params.readyOnly ?? false,
    statuses: [...new Set(params.statuses)].sort(),
    quality: [...new Set(params.quality)].sort(),
    updated: [...new Set(params.updated)].sort(),
    sort: params.sort ?? "Newest",
  };
}

export function normalizeDashboardListParams(
  params: DashboardListParams = {},
): Required<DashboardListParams> {
  return {
    ...normalizePagination(params),
    search: params.search?.trim() ?? "",
    content: [...new Set(params.content)].sort(),
    datasetIds: [
      ...new Set(params.datasetIds?.map((id) => id.toLowerCase())),
    ].sort(),
    updated: [...new Set(params.updated)].sort(),
    sort: params.sort ?? "LastUpdated",
  };
}
