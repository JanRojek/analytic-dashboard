import { useQuery } from "@tanstack/react-query";
import { useSession } from "../../session/SessionContext";
import { queryKeys } from "../../data/queryKeys";
import type { QueryConfig } from "../../data/types";

export function useChartData(
  datasetId: string,
  config: QueryConfig,
  enabled = true,
) {
  const { adapter, cacheScope } = useSession();

  return useQuery({
    queryKey: queryKeys.analytics.chartData(cacheScope, datasetId, config),
    queryFn: () => adapter.query(datasetId, config),
    enabled,
  });
}

export function useExplorationResults(
  datasetId: string,
  versionId: string | undefined,
  config: QueryConfig,
  enabled = true,
) {
  const { adapter, cacheScope } = useSession();

  return useQuery({
    queryKey: queryKeys.analytics.exploration(
      cacheScope,
      datasetId,
      versionId,
      config,
    ),
    queryFn: () => adapter.query(datasetId, config),
    enabled,
  });
}

export function useWidgetData(
  dashboardId: string | undefined,
  widgetId: string | undefined,
) {
  const { adapter, cacheScope } = useSession();

  return useQuery({
    queryKey: queryKeys.dashboards.widgetData(
      cacheScope,
      dashboardId,
      widgetId,
    ),
    queryFn: () => adapter.widgetData(dashboardId!, widgetId!),
    enabled: Boolean(dashboardId && widgetId),
  });
}
