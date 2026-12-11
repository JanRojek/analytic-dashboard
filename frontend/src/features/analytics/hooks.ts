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
