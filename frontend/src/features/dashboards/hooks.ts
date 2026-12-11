import {
  useMutation,
  useQueries,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query";
import { ApiError } from "../../data/api";
import { useSession } from "../../session/SessionContext";
import { queryKeys } from "../../data/queryKeys";
import { normalizeDashboardListParams } from "../../data/pagination";
import type {
  DashboardListParams,
  DashboardWidgetUpdate,
} from "../../data/types";

export function useDashboards(
  params: DashboardListParams = {},
  enabled = true,
  keepPreviousPage = false,
) {
  const { adapter, cacheScope } = useSession();
  const filters = normalizeDashboardListParams(params);

  return useQuery({
    queryKey: queryKeys.dashboards.page(
      cacheScope,
      filters.page,
      filters.pageSize,
      filters,
    ),
    queryFn: () => adapter.listDashboards(filters),
    enabled,
    placeholderData: keepPreviousPage
      ? (data, previousQuery) =>
          previousQuery?.queryKey[1] === cacheScope ? data : undefined
      : undefined,
  });
}

export function useDashboard(dashboardId: string, enabled = true) {
  const { adapter, cacheScope } = useSession();

  return useQuery({
    queryKey: queryKeys.dashboards.detail(cacheScope, dashboardId),
    queryFn: () => adapter.getDashboard(dashboardId),
    enabled: enabled && Boolean(dashboardId),
    retry: (count, error) =>
      !(error instanceof ApiError && error.status === 404) && count < 1,
  });
}

export function useDashboardEditorState(dashboardId: string, enabled = true) {
  const { adapter, cacheScope } = useSession();

  return useQuery({
    queryKey: queryKeys.dashboards.editorState(cacheScope, dashboardId),
    queryFn: ({ signal }) =>
      adapter.getDashboardEditorState(dashboardId, signal),
    enabled: enabled && Boolean(dashboardId),
    refetchOnMount: "always",
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  });
}

export function useCreateDashboard() {
  const { adapter, cacheScope } = useSession();
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: (name: string) => adapter.createDashboard(name),

    onSuccess: async () => {
      await queryClient.invalidateQueries({
        queryKey: queryKeys.dashboards.list(cacheScope),
      });
    },
  });
}

export function useRenameDashboard() {
  const { adapter, cacheScope } = useSession();
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: ({
      dashboardId,
      name,
    }: {
      dashboardId: string;
      name: string;
    }) => adapter.renameDashboard(dashboardId, name),
    onSuccess: async (_, { dashboardId }) => {
      await Promise.all([
        queryClient.invalidateQueries({
          queryKey: queryKeys.dashboards.list(cacheScope),
        }),
        queryClient.invalidateQueries({
          queryKey: queryKeys.dashboards.detail(cacheScope, dashboardId),
        }),
        queryClient.invalidateQueries({
          queryKey: queryKeys.dashboards.editorState(cacheScope, dashboardId),
          refetchType: "inactive",
        }),
        queryClient.invalidateQueries({
          queryKey: queryKeys.datasets.usageList(cacheScope),
        }),
      ]);
    },
  });
}

export function useDuplicateDashboard() {
  const { adapter, cacheScope } = useSession();
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: ({
      dashboardId,
      name,
    }: {
      dashboardId: string;
      name: string;
    }) => adapter.duplicateDashboard(dashboardId, name),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({
          queryKey: queryKeys.dashboards.list(cacheScope),
        }),
        queryClient.invalidateQueries({
          queryKey: queryKeys.datasets.usageList(cacheScope),
        }),
      ]);
    },
  });
}

export function useDeleteDashboard() {
  const { adapter, cacheScope } = useSession();
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: (dashboardId: string) => adapter.deleteDashboard(dashboardId),

    onSuccess: async (_, dashboardId) => {
      queryClient.removeQueries({
        queryKey: queryKeys.dashboards.detail(cacheScope, dashboardId),
      });
      queryClient.removeQueries({
        queryKey: queryKeys.dashboards.widgets(cacheScope, dashboardId),
      });
      queryClient.removeQueries({
        queryKey: queryKeys.dashboards.editorState(cacheScope, dashboardId),
      });
      await Promise.all([
        queryClient.invalidateQueries({
          queryKey: queryKeys.dashboards.list(cacheScope),
        }),
        queryClient.invalidateQueries({
          queryKey: queryKeys.datasets.usageList(cacheScope),
        }),
      ]);
    },
  });
}

export function useUpdateDashboardWidgets(dashboardId: string) {
  const { adapter, cacheScope } = useSession();
  const queryClient = useQueryClient();

  return useMutation({
    mutationKey: queryKeys.dashboards.writeWidgets(cacheScope, dashboardId),
    mutationFn: ({
      updates,
      expectedRevision,
    }: {
      updates: DashboardWidgetUpdate[];
      expectedRevision: number;
    }) =>
      adapter.updateDashboardWidgets(dashboardId, updates, expectedRevision),

    onSuccess: () => {
      void queryClient.invalidateQueries({
        queryKey: queryKeys.datasets.usageList(cacheScope),
      });
      void queryClient.invalidateQueries({
        queryKey: queryKeys.dashboards.list(cacheScope),
      });
      void queryClient.invalidateQueries({
        queryKey: queryKeys.dashboards.detail(cacheScope, dashboardId),
      });

      void queryClient.invalidateQueries({
        queryKey: queryKeys.dashboards.widgets(cacheScope, dashboardId),
      });
    },
  });
}

export function useDashboardDatasetNames(ids: string[]) {
  const { adapter, cacheScope } = useSession();
  const results = useQueries({
    queries: ids.map((id) => ({
      queryKey: queryKeys.datasets.detail(cacheScope, id),
      queryFn: () => adapter.getDataset(id),
      retry: (count: number, error: unknown) =>
        !(error instanceof ApiError && error.status === 404) && count < 1,
    })),
  });

  return new Map(
    ids.map((id, index) => [
      id,
      results[index].data?.name ??
        (results[index].isError ? "Dataset unavailable" : "Loading dataset…"),
    ]),
  );
}
