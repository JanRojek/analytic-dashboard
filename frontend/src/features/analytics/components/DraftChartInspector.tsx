import { useMutation, useQueryClient } from "@tanstack/react-query";
import { Button, TextInput } from "@mantine/core";

import { ErrorState } from "../../../components/Feedback";
import { queryKeys } from "../../../data/queryKeys";
import type {
  Dashboard,
  QueryConfig,
  Widget,
  WidgetLayout,
} from "../../../data/types";
import { useSession } from "../../../session/SessionContext";
import { useDataset, useDatasetProfile } from "../../data/hooks";
import { DatasetSelect } from "../../data/components/DatasetSelect";
import { appendChartToDashboard } from "../appendChartToDashboard";

import { defaults, queryCaption } from "../chartConfig";
import type { DraftWidget } from "../draftWidgets";
import { QueryFields } from "./QueryFields";

type DraftChartInspectorProps = {
  dashboard: Pick<Dashboard, "id" | "projectId">;
  draft: DraftWidget;
  layout: WidgetLayout;
  onChange: (patch: Partial<DraftWidget>) => void;
  onDiscard: () => void;
  onCreated: (widget: Widget) => void;
};

export function DraftChartInspector({
  dashboard,
  draft,
  layout,
  onChange,
  onDiscard,
  onCreated,
}: DraftChartInspectorProps) {
  const { adapter, mode } = useSession();
  const queryClient = useQueryClient();
  const dataset = useDataset(
    dashboard.projectId,
    draft.datasetId ?? "",
    Boolean(draft.datasetId),
  );
  const profile = useDatasetProfile(
    dashboard.projectId,
    draft.datasetId ?? "",
    Boolean(draft.datasetId),
  );

  const suggested = profile.data ? defaults(profile.data) : null;
  const query: QueryConfig | null = suggested
    ? {
        groupByColumn: draft.groupByColumn ?? suggested.groupByColumn,
        measureColumn: draft.measureColumn ?? suggested.measureColumn,
        aggregation: draft.aggregation ?? suggested.aggregation,
      }
    : null;

  const datasetIsAvailable =
    Boolean(dataset.data?.currentVersion) && !dataset.isError;
  const canApply = Boolean(
    datasetIsAvailable && query?.groupByColumn && query.measureColumn,
  );

  const create = useMutation({
    mutationFn: async () => {
      if (!draft.datasetId || !query?.groupByColumn || !query.measureColumn) {
        throw new Error("Choose a dataset, group and measure first.");
      }

      const input = {
        datasetId: draft.datasetId,
        type: draft.type,
        title: draft.title.trim() || queryCaption(query),
        ...query,
        layout,
      };

      const result = await adapter.query(
        dashboard.projectId,
        draft.datasetId,
        query,
      );

      if (!result.length) {
        throw new Error(
          "This question returned no values. Try another measure.",
        );
      }

      const widgetId = crypto.randomUUID();
      const widget: Widget = {
        ...input,
        id: widgetId,
        dashboardId: dashboard.id,
        createdAtUtc: new Date().toISOString(),
        layout: { ...layout },
      };

      if (mode === "demo") {
        await appendChartToDashboard(
          adapter,
          dashboard.projectId,
          dashboard.id,
          input,
          { widgetId, layout },
        );

        await Promise.all([
          queryClient.invalidateQueries({
            queryKey: queryKeys.dashboards.widgets(
              dashboard.projectId,
              dashboard.id,
            ),
          }),
          queryClient.invalidateQueries({
            queryKey: queryKeys.dashboards.detail(
              dashboard.projectId,
              dashboard.id,
            ),
          }),
        ]);
      }

      return widget;
    },
    onSuccess: (widget) => onCreated(widget),
  });

  return (
    <div className="inspector-section">
      <TextInput
        label="Chart title"
        placeholder="Untitled chart"
        maxLength={200}
        value={draft.title}
        disabled={create.isPending}
        onChange={(event) => onChange({ title: event.currentTarget.value })}
      />

      <span className="inspector-label">Data &amp; question</span>

      <DatasetSelect
        projectId={dashboard.projectId}
        value={draft.datasetId}
        disabled={create.isPending}
        onChange={(datasetId) => {
          if (datasetId === draft.datasetId) return;
          onChange({
            datasetId,
            groupByColumn: null,
            measureColumn: null,
            aggregation: null,
          });
        }}
      />

      {draft.datasetId && (
        <>
          {profile.isPending ? (
            <p className="muted">Reading dataset columns…</p>
          ) : profile.isError ? (
            <ErrorState error={profile.error} retry={() => profile.refetch()} />
          ) : profile.data && query ? (
            <>
              <QueryFields
                profile={profile.data}
                config={query}
                onChange={(updated) => onChange(updated)}
              />
              {canApply && (
                <p className="analytics-note">{queryCaption(query)}</p>
              )}
            </>
          ) : null}
        </>
      )}

      {create.isError && <ErrorState error={create.error} />}

      <Button
        fullWidth
        mt="lg"
        loading={create.isPending}
        disabled={!canApply}
        onClick={() => create.mutate()}
      >
        Apply data to chart
      </Button>

      <p className="analytics-note">
        {mode === "api"
          ? "Applying data adds the configured chart to your editor. Save changes to publish it."
          : "Your unfinished chart stays in this browser. Applying data saves it to the demo dashboard."}
      </p>

      <Button
        fullWidth
        variant="subtle"
        color="red"
        disabled={create.isPending}
        onClick={onDiscard}
      >
        Discard draft
      </Button>
    </div>
  );
}
