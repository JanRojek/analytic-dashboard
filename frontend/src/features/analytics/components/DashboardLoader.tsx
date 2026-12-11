import { Link, useParams } from "react-router-dom";

import { ErrorState, LoadingState } from "../../../components/Feedback";
import { useDashboardEditorState } from "../../dashboards/hooks";

import { DashboardWorkspace } from "./DashboardWorkspace";

export function DashboardLoader({ editing }: { editing: boolean }) {
  const { dashboardId = "" } = useParams();

  return (
    <DashboardLoaderContent
      key={`${dashboardId}:${editing}`}

      dashboardId={dashboardId}
      editing={editing}
    />
  );
}

function DashboardLoaderContent({
  dashboardId,
  editing,
}: {
  dashboardId: string;
  editing: boolean;
}) {
  const editorState = useDashboardEditorState(dashboardId);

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

  return (
    <DashboardWorkspace
      dashboard={editorState.data.dashboard}
      sourceWidgets={editorState.data.widgets}
      snapshotReady={!editorState.isFetching}
      editing={editing}
    />
  );
}
