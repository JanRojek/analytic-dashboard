import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ApiError } from "../../data/api";
import { useSession } from "../../session/SessionContext";
import { queryKeys } from "../../data/queryKeys";
import { normalizeDashboardListParams } from "../../data/pagination";
import type {
  DashboardListParams,
  DashboardWidgetUpdate,
} from "../../data/types";

export function useDashboards(params: DashboardListParams = {}) {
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
  });
}

export function useDashboardEditorState(dashboardId: string) {
  const { adapter, cacheScope } = useSession();

  return useQuery({
    queryKey: queryKeys.dashboards.editorState(cacheScope, dashboardId),
    queryFn: () => adapter.getDashboardEditorState(dashboardId),
    enabled: Boolean(dashboardId),
    refetchOnMount: "always",
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  });
}

export function useDashboardWidgets(dashboardId: string | undefined) {
  const { adapter, cacheScope } = useSession();

  return useQuery({
    queryKey: queryKeys.dashboards.widgets(cacheScope, dashboardId),
    queryFn: () => adapter.listWidgets(dashboardId!),
    enabled: Boolean(dashboardId),
    retry: (failureCount, error) =>
      !(error instanceof ApiError && error.status === 404) && failureCount < 1,
  });
}

export function useCreateDashboard() {
  const { adapter, cacheScope } = useSession();
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: (name: string) => adapter.createDashboard(name),

    onSuccess: async (dashboard) => {
      queryClient.setQueryData(
        queryKeys.dashboards.detail(cacheScope, dashboard.id),
        dashboard,
      );
      await queryClient.invalidateQueries({
        queryKey: queryKeys.dashboards.list(cacheScope),
      });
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
      await queryClient.invalidateQueries({
        queryKey: queryKeys.dashboards.list(cacheScope),
      });
    },
  });
}

export function useUpdateDashboardWidgets() {
  const { adapter, cacheScope } = useSession();
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: ({
      dashboardId,
      updates,
      expectedRevision,
    }: {
      dashboardId: string;
      updates: DashboardWidgetUpdate[];
      expectedRevision: number;
    }) =>
      adapter.updateDashboardWidgets(dashboardId, updates, expectedRevision),

    onSuccess: (_, { dashboardId }) => {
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
