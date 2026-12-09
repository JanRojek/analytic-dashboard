import { Button } from "@mantine/core";
import { ChevronRight, LayoutDashboard } from "lucide-react";
import { Link } from "react-router-dom";

import { InlineMessage } from "../../../components/feedback/WorkspaceFeedback";
import type { useDatasetUsage } from "../hooks";

export function DatasetUsageSection({
  usage,
}: {
  usage: ReturnType<typeof useDatasetUsage>;
}) {
  const dashboards = usage.data;

  return (
    <section className="dataset-dialog-section" aria-label="Used by dashboards">
      <div className="dataset-dialog-usage-heading">
        <h3>Used by dashboards</h3>
        {usage.isSuccess && !usage.isFetching && dashboards && (
          <span className="muted">
            {dashboards.length}{" "}
            {dashboards.length === 1 ? "dashboard" : "dashboards"}
          </span>
        )}
      </div>
      {usage.isFetching || usage.isPending ? (
        <p className="muted" role="status">
          Checking dashboard usage…
        </p>
      ) : usage.isError ? (
        <>
          <InlineMessage
            tone="error"
            title="Could not load dashboard usage"
            role="alert"
          >
            Try again to see which dashboards use this dataset.
          </InlineMessage>
          <Button variant="outline" onClick={() => void usage.refetch()}>
            Try again
          </Button>
        </>
      ) : dashboards?.length ? (
        <ul className="dataset-dialog-links" role="list">
          {dashboards.map(({ id, name }) => (
            <li key={id}>
              <Link to={`/dashboards/${encodeURIComponent(id)}/view`}>
                <span className="dataset-dialog-dashboard-icon">
                  <LayoutDashboard
                    size={18}
                    strokeWidth={1.75}
                    aria-hidden="true"
                  />
                </span>
                <span>{name}</span>
                <ChevronRight className="muted" size={16} aria-hidden="true" />
              </Link>
            </li>
          ))}
        </ul>
      ) : (
        <p className="dataset-dialog-usage-empty muted">
          <LayoutDashboard size={18} strokeWidth={1.75} aria-hidden="true" />
          No dashboards use this dataset.
        </p>
      )}
    </section>
  );
}
