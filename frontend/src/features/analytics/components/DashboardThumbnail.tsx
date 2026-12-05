import { Icon } from "../../../components/Icon";
import { ApiError } from "../../../data/api";
import { useDashboardWidgets } from "../../dashboards/hooks";
import { useSession } from "../../../session/SessionContext";
import { editorScope, readEditor } from "../../../mocks/editor";

import { orderedWidgets } from "../dashboardUtils";
import { WidgetChart } from "./WidgetChart";

export function DashboardThumbnail({ dashboardId }: { dashboardId: string }) {
  const { mode, session } = useSession();
  const widgets = useDashboardWidgets(dashboardId);

  const saved = readEditor(
    editorScope(mode, session?.user.id || ""),
    dashboardId,
    false,
  ).document;

  const ordered = widgets.isSuccess ? orderedWidgets(widgets.data, saved) : [];
  const dashboardUnavailable =
    widgets.error instanceof ApiError && widgets.error.status === 404;

  return (
    <div className="dashboard-thumbnail" aria-hidden="true">
      <div className="thumbnail-heading">
        <b />
        <span />
      </div>

      {widgets.isError ? (
        <div className="thumbnail-empty">
          <Icon name="warning" size={30} />
          <span>
            {dashboardUnavailable
              ? "Dashboard unavailable"
              : "Could not load preview"}
          </span>
        </div>
      ) : ordered.length ? (
        <div className="thumbnail-charts">
          {ordered.slice(0, 2).map((widget) => (
            <div key={widget.id}>
              <span className="thumbnail-chart-title">{widget.title}</span>
              <WidgetChart widget={widget} compact />
            </div>
          ))}
        </div>
      ) : (
        <div className="thumbnail-empty">
          <Icon name="dashboard" size={30} />
          <span>
            {widgets.isPending
              ? "Loading canvas…"
              : "Your next story starts here"}
          </span>
        </div>
      )}
    </div>
  );
}
