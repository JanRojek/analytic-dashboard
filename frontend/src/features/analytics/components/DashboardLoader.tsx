import { useEffect, useLayoutEffect, useState } from "react";
import { useQuery, skipToken, useQueryClient } from "@tanstack/react-query";
import { queryKeys } from "../../../data/queryKeys";
import { useSession } from "../../../session/SessionContext";
import { Link, useParams } from "react-router-dom";
import { Button, Group, Stack, Text, Title } from "@mantine/core";

import type { DashboardEditorState } from "../../../data/types";
import { editorScope } from "../../../mocks/editor";

import { ErrorState } from "../../../components/feedback/ErrorState";
import { LoadingState } from "../../../components/feedback/LoadingState";
import { useDashboardEditorState } from "../../dashboards/hooks";

import { cancelOnEditorEntry } from "../thumbnails/thumbnailWork";
import { DashboardWorkspace } from "./DashboardWorkspace";
import { matchesSavedWidgets } from "../editor/editorSnapshot";
import {
  readSnapshotDrafts,
  removeObsoleteDraftMarkers,
  skipSnapshotRecoveryState,
  snapshotDraftKey,
  type SnapshotDraft,
} from "../editor/editorSnapshotDraft";

export function DashboardLoader({ editing }: { editing: boolean }) {
  const { dashboardId = "" } = useParams();

  return (
    <DashboardEntry
      key={`${dashboardId}:${editing}`}
      dashboardId={dashboardId}
      editing={editing}
    />
  );
}

// Gate only a new history. Subscribing an already running editor to its
// own exit would unmount it before the route had actually changed.
function DashboardEntry({
  dashboardId,
  editing,
}: {
  dashboardId: string;
  editing: boolean;
}) {
  const { cacheScope } = useSession();
  const client = useQueryClient();
  const key = queryKeys.dashboards.writeWidgets(cacheScope, dashboardId);
  useLayoutEffect(() => {
    if (editing) cancelOnEditorEntry(cacheScope, dashboardId);
  }, [editing, cacheScope, dashboardId]);
  const [owner] = useState(
    () => client.getQueryData<{ owner: string }>(key)?.owner,
  );
  const write = useQuery<{ owner: string } | null>({
    queryKey: key,
    queryFn: skipToken,
    subscribed: !!owner,
  });
  if (owner && write.data?.owner === owner)
    return <LoadingState label="Finishing your dashboard save…" />;
  return <DashboardLoaderContent dashboardId={dashboardId} editing={editing} />;
}

function DashboardLoaderContent({
  dashboardId,
  editing,
}: {
  dashboardId: string;
  editing: boolean;
}) {
  const editorState = useDashboardEditorState(dashboardId);
  const { mode } = useSession();

  // Cached data may be stale. On each Edit/Preview mount wait until a new
  // snapshot has been fetched before constructing an editor history.
  if (!editorState.isFetchedAfterMount && !editorState.isError) {
    return (
      <div className="canvas-loading">
        <LoadingState label="Opening your dashboard…" />
      </div>
    );
  }

  if (editorState.isError) {
    return (
      <div className="canvas-loading">
        <Link className="text-link" to={`/dashboards`}>
          Back to dashboards
        </Link>
        <ErrorState
          error={editorState.error}
          retry={() => void editorState.refetch()}
        />
      </div>
    );
  }

  if (!editorState.data) {
    return (
      <div className="canvas-loading">
        <LoadingState label="Opening your dashboard…" />
      </div>
    );
  }

  if (editing && mode === "api") {
    return (
      <DashboardRecovery
        state={editorState.data}
        snapshotReady={!editorState.isFetching}
      />
    );
  }

  return (
    <DashboardWorkspace
      dashboard={editorState.data.dashboard}
      sourceWidgets={editorState.data.widgets}
      snapshotReady={!editorState.isFetching}
      editing={editing}
    />
  );
}

function DashboardRecovery({
  state,
  snapshotReady,
}: {
  state: DashboardEditorState;
  snapshotReady: boolean;
}) {
  const { mode, session } = useSession();
  const key = snapshotDraftKey(
    editorScope(mode, session?.user.id ?? ""),
    state.dashboard.id,
  );
  const [drafts] = useState(() =>
    window.history.state?.[skipSnapshotRecoveryState] === key
      ? []
      : readSnapshotDrafts(key).filter(
          (draft) =>
            !matchesSavedWidgets(draft.snapshot.widgets, state.widgets),
        ),
  );
  useEffect(() => {
    removeObsoleteDraftMarkers(key);
    if (window.history.state?.[skipSnapshotRecoveryState] === key) {
      const historyState = { ...window.history.state };
      delete historyState[skipSnapshotRecoveryState];
      window.history.replaceState(historyState, "");
    }
  }, [key]);
  const [selected, setSelected] = useState<SnapshotDraft | null | undefined>(
    () => (drafts.length > 1 ? undefined : (drafts[0] ?? null)),
  );

  if (selected === undefined) {
    return (
      <Stack className="canvas-loading" align="start" gap="md">
        <Title order={2}>Recover dashboard edits</Title>
        <Text>Choose a draft to open. The other drafts will be kept.</Text>
        {drafts.map((draft, index) => (
          <Group key={draft.key} wrap="wrap">
            <Button variant="outline" onClick={() => setSelected(draft)}>
              Open draft {index + 1}
            </Button>
            <Text size="sm">
              {draft.updatedAt
                ? new Date(draft.updatedAt).toLocaleString()
                : "Earlier draft"}
              {" · "}Revision {draft.baseRevision}
              {" · "}
              {draft.snapshot.widgets.length} charts
              {draft.snapshot.widgets[0] &&
                ` · ${draft.snapshot.widgets[0].title}`}
            </Text>
          </Group>
        ))}
        <Button variant="subtle" onClick={() => setSelected(null)}>
          Open saved dashboard
        </Button>
      </Stack>
    );
  }

  return (
    <DashboardWorkspace
      dashboard={state.dashboard}
      sourceWidgets={state.widgets}
      snapshotReady={snapshotReady}
      editing
      recoveredDraft={selected}
    />
  );
}
