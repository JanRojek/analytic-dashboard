import { Button } from "@mantine/core";
import { Database, Info, Layers } from "lucide-react";

import { DataFormatIcon } from "../../components/icons/DataFormatIcon";
import { RelatedResources } from "../../components/library/RelatedResources";
import type { DashboardListItem } from "../../data/types";
import { datasetWorkspacePath } from "../data/datasetLibraryActions";
import { date, number } from "../data/formatters";
import { useDashboard } from "./hooks";
import { InlineMessage } from "../../components/feedback/InlineMessage";
import { WorkspaceDialog } from "../../components/overlays/WorkspaceDialog";
import { dashboardDialogMessage } from "./dashboardDialogMessage";

export function DashboardDetailsDialog({
  dashboard,
  onClose,
}: {
  dashboard: DashboardListItem;
  onClose: () => void;
}) {
  const details = useDashboard(dashboard.id);
  const metadata = details.data;
  return (
    <WorkspaceDialog
      opened
      onClose={onClose}
      size={640}
      truncateTitle
      title={`${metadata?.name ?? dashboard.name} – details`}
      icon={Info}
      tone="information"
    >
      <div className="aperture-dialog-scroll dashboard-details">
        {details.isError ? (
          <section className="aperture-resource-dialog-section">
            <InlineMessage
              tone="error"
              title="Could not load dashboard details"
              role="alert"
            >
              {dashboardDialogMessage(details.error)}
            </InlineMessage>
            <Button variant="outline" onClick={() => void details.refetch()}>
              Try again
            </Button>
          </section>
        ) : !metadata ? (
          <p className="muted" role="status">
            Loading dashboard details…
          </p>
        ) : (
          <>
            <section
              className="aperture-resource-dialog-section"
              aria-label="General information"
            >
              <h3>General information</h3>
              <dl className="aperture-resource-dialog-metadata">
                <div>
                  <dt>Created</dt>
                  <dd>{date(metadata.createdAtUtc)}</dd>
                </div>
                <div>
                  <dt>Last updated</dt>
                  <dd>
                    {metadata.lastUpdatedAtUtc
                      ? date(metadata.lastUpdatedAtUtc)
                      : "—"}
                  </dd>
                </div>
                <div>
                  <dt>Widgets</dt>
                  <dd>{number.format(metadata.widgetCount)}</dd>
                </div>
                <div>
                  <dt>Data sources</dt>
                  <dd>{number.format(metadata.datasets.length)}</dd>
                </div>
              </dl>
            </section>
            <section
              className="aperture-resource-dialog-section"
              aria-label="Data sources"
            >
              <h3>Data sources</h3>
              {metadata.datasets.length > 0 ? (
                <RelatedResources
                  items={metadata.datasets.map((dataset) => ({
                    id: dataset.id,
                    href: datasetWorkspacePath(dataset.id),
                    name: dataset.name,
                    icon:
                      dataset.datasetType === "Prepared" ? (
                        <Layers size={18} aria-hidden="true" />
                      ) : (
                        <DataFormatIcon format={dataset.sourceFormat} />
                      ),
                    description:
                      dataset.datasetType === "Prepared"
                        ? "Prepared dataset"
                        : `Original · ${dataset.sourceFormat ?? "Unknown format"}`,
                  }))}
                />
              ) : (
                <p className="aperture-related-empty muted">
                  <Database size={18} aria-hidden="true" /> No datasets are used
                  by this dashboard.
                </p>
              )}
            </section>
          </>
        )}
      </div>
      <div className="aperture-dialog-footer">
        <Button variant="outline" onClick={onClose}>
          Close
        </Button>
      </div>
    </WorkspaceDialog>
  );
}
