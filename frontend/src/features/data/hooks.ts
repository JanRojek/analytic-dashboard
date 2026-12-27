import {
  keepPreviousData,
  useMutation,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query";
import { useSession } from "../../session/SessionContext";
import { queryKeys } from "../../data/queryKeys";
import type { DatasetListParams } from "../../data/types";
import { normalizeDatasetListParams } from "../../data/pagination";
import { hasActiveImport } from "./datasetLibraryActions";

export function useDatasets(
  params: DatasetListParams = {},
  enabled = true,
  { keepPreviousPage = false, pollImports = false } = {},
) {
  const { adapter, cacheScope, mode } = useSession();
  const filters = normalizeDatasetListParams(params);
  const {
    page,
    pageSize,
    search,
    readyOnly,
    statuses,
    sort,
    quality,
    datasetType,
    updated,
  } = filters;

  return useQuery({
    queryKey: queryKeys.datasets.page(
      cacheScope,
      page,
      pageSize,
      search,
      readyOnly,
      statuses,
      sort,
      quality,
      datasetType,
      updated,
    ),
    queryFn: () => adapter.listDatasets(filters),
    enabled,
    placeholderData: keepPreviousPage
      ? (previous, previousQuery) =>
          previousQuery?.queryKey[1] === cacheScope
            ? keepPreviousData(previous)
            : undefined
      : undefined,
    refetchInterval: (query) =>
      pollImports &&
      mode === "api" &&
      !query.state.error &&
      query.state.data?.items.some(hasActiveImport)
        ? 4_000
        : false,
  });
}

const IMPORT_STATUS_POLL_INTERVAL_MS = 750;

export function useImportStatus(
  datasetId: string,
  enabled = true,
  fresh = false,
) {
  const { adapter, cacheScope, mode } = useSession();

  return useQuery({
    queryKey: queryKeys.datasets.importStatus(cacheScope, datasetId),
    queryFn: () => adapter.getImportStatus(datasetId),

    enabled: mode === "api" && enabled && Boolean(datasetId),
    refetchOnMount: fresh ? "always" : undefined,

    refetchInterval: (query) => {
      if (query.state.error) return false;

      const status = query.state.data?.status;

      if (status === "Completed" || status === "Failed") {
        return false;
      }

      return IMPORT_STATUS_POLL_INTERVAL_MS;
    },
  });
}

export function useDeleteDataset() {
  const { adapter, cacheScope } = useSession();
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: (datasetId: string) => adapter.deleteDataset(datasetId),

    onSuccess: async (_, datasetId) => {
      await queryClient.invalidateQueries({
        queryKey: queryKeys.datasets.list(cacheScope),
      });

      // Discard cached information derived from the deleted source.
      const removedDatasetKeys = [
        queryKeys.datasets.detail(cacheScope, datasetId),
        queryKeys.datasets.usage(cacheScope, datasetId),
        queryKeys.datasets.profile(cacheScope, datasetId),
        queryKeys.datasets.importStatus(cacheScope, datasetId),
        ["dataset-rows", cacheScope, datasetId],
        ["prepared-preview", cacheScope, datasetId],
        ["chart-data", cacheScope, datasetId],
      ];

      for (const queryKey of removedDatasetKeys) {
        queryClient.removeQueries({ queryKey });
      }

      // Deletion detaches dependent widgets and advances dashboard revisions.
      // Mark editor snapshots/details stale, but do not refetch an active editor:
      // its local unsaved state must not be replaced by a server snapshot.
      await Promise.all([
        queryClient.invalidateQueries({
          queryKey: queryKeys.dashboards.list(cacheScope),
        }),
        queryClient.invalidateQueries({
          queryKey: queryKeys.dashboards.details(cacheScope),
        }),
        queryClient.invalidateQueries({
          queryKey: ["dashboard-editor-state", cacheScope],
          refetchType: "inactive",
        }),
        queryClient.invalidateQueries({
          queryKey: ["widgets", cacheScope],
        }),
        queryClient.invalidateQueries({
          queryKey: ["widget-data", cacheScope],
        }),
      ]);
    },
  });
}

export function useRenameDataset() {
  const { adapter, cacheScope } = useSession();
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: ({ datasetId, name }: { datasetId: string; name: string }) =>
      adapter.renameDataset(datasetId, name),
    onSuccess: async (_, { datasetId }) => {
      await Promise.all([
        queryClient.invalidateQueries({
          queryKey: queryKeys.datasets.list(cacheScope),
        }),
        queryClient.invalidateQueries({
          queryKey: queryKeys.datasets.detail(cacheScope, datasetId),
        }),
        queryClient.invalidateQueries({
          queryKey: queryKeys.datasets.profile(cacheScope, datasetId),
        }),
        queryClient.invalidateQueries({
          queryKey: queryKeys.dashboards.details(cacheScope),
        }),
        queryClient.invalidateQueries({
          queryKey: ["prepared-preview", cacheScope, datasetId],
        }),
      ]);
    },
  });
}

export function useDatasetUsage(datasetId: string, enabled: boolean) {
  const { adapter, cacheScope } = useSession();

  return useQuery({
    queryKey: queryKeys.datasets.usage(cacheScope, datasetId),
    queryFn: () => adapter.getDatasetUsage(datasetId),
    enabled: enabled && Boolean(datasetId),
    staleTime: 0,
    refetchOnMount: "always",
  });
}

export function useDataset(datasetId: string, enabled = true, fresh = false) {
  const { adapter, cacheScope } = useSession();

  return useQuery({
    queryKey: queryKeys.datasets.detail(cacheScope, datasetId),
    queryFn: () => adapter.getDataset(datasetId),
    enabled: enabled && Boolean(datasetId),
    refetchOnMount: fresh ? "always" : undefined,
  });
}

export function useDatasetProfile(datasetId: string, enabled = true) {
  const { adapter, cacheScope } = useSession();

  return useQuery({
    queryKey: queryKeys.datasets.profile(cacheScope, datasetId),
    queryFn: () => adapter.getProfile(datasetId),
    enabled,
  });
}

export function useDatasetRows(
  datasetId: string,
  page: number,
  pageSize: number,
  enabled = true,
) {
  const { adapter, cacheScope } = useSession();

  return useQuery({
    queryKey: queryKeys.datasets.rows(cacheScope, datasetId, page, pageSize),
    queryFn: () => adapter.getDatasetRows(datasetId, page, pageSize),
    enabled,
  });
}

export function useImportDataset() {
  const { adapter, cacheScope } = useSession();
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: (input: {
      sessionId: string;
      revision: number;
      name: string;
    }) =>
      adapter.importSessions.confirm(
        input.sessionId,
        input.revision,
        input.name,
      ),

    onSuccess: async () => {
      await queryClient.invalidateQueries({
        queryKey: queryKeys.datasets.list(cacheScope),
      });
    },
  });
}
