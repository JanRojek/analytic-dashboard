import { useEffect } from "react";
import { Button } from "@mantine/core";
import { useQueryClient } from "@tanstack/react-query";
import { Info } from "lucide-react";

import { InlineMessage } from "../../../components/feedback/InlineMessage";
import { HelpTooltip } from "../../../components/overlays/HelpTooltip";
import { WorkspaceDialog } from "../../../components/overlays/WorkspaceDialog";
import { queryKeys } from "../../../data/queryKeys";
import type { DatasetListItem } from "../../../data/types";
import { useSession } from "../../../session/SessionContext";
import { datasetWorkspacePath } from "../datasetLibraryActions";
import { date, fileSize, number } from "../formatters";
import { useDataset, useDatasetUsage } from "../hooks";
import { DatasetLibraryQuality } from "./DatasetLibraryQuality";
import { DatasetLibraryStatus } from "./DatasetLibraryStatus";
import { DatasetUsageSection } from "./DatasetUsageSection";

export function DatasetDetailsDialog({
  dataset,
  onClose,
}: {
  dataset: DatasetListItem;
  onClose: () => void;
}) {
  const details = useDataset(dataset.id, true, true);
  const usage = useDatasetUsage(dataset.id, true);
  const client = useQueryClient();
  const { cacheScope } = useSession();
  const metadata = details.isSuccess ? details.data : undefined;
  const version = metadata?.currentVersion;
  const detailsVersionId = version?.id ?? null;
  const listVersionId = dataset.currentVersion?.id ?? null;
  const versionsDiffer =
    Boolean(metadata) && listVersionId !== detailsVersionId;

  useEffect(() => {
    if (versionsDiffer) {
      void client.invalidateQueries({
        queryKey: queryKeys.datasets.list(cacheScope),
      });
    }
  }, [cacheScope, client, detailsVersionId, listVersionId, versionsDiffer]);

  return (
    <WorkspaceDialog
      opened
      truncateTitle
      onClose={onClose}
      size={640}
      title={`${metadata?.name ?? dataset.name} – details`}
      subtitle={
        dataset.datasetType === "Original"
          ? `Original dataset · ${dataset.sourceFormat ?? "Unknown format"}`
          : "Prepared dataset"
      }
      icon={Info}
      tone="information"
    >
      <div className="aperture-dialog-scroll dataset-dialog">
        {details.isError ? (
          <section
            className="aperture-resource-dialog-section"
            aria-label="General information"
          >
            <InlineMessage
              tone="error"
              title="Could not load dataset details"
              role="alert"
            >
              Try again to load the dataset metadata.
            </InlineMessage>
            <Button variant="outline" onClick={() => void details.refetch()}>
              Try again
            </Button>
          </section>
        ) : !metadata ||
          (details.isFetching && !details.isFetchedAfterMount) ? (
          <p className="muted" role="status">
            Loading dataset details…
          </p>
        ) : (
          <>
            <div className="dataset-dialog-indicators aperture-library-status-group">
              <DatasetLibraryStatus
                status={
                  version
                    ? "Ready"
                    : dataset.status === "Ready"
                      ? "Unknown"
                      : dataset.status
                }
              />
              {versionsDiffer ? (
                <span className="muted">
                  Quality not available for this version
                </span>
              ) : (
                <DatasetLibraryQuality
                  dataset={dataset}
                  href={version ? datasetWorkspacePath(dataset.id) : undefined}
                />
              )}
            </div>
            <section
              className="aperture-resource-dialog-section"
              aria-label="General information"
            >
              <h3>General information</h3>
              <dl className="aperture-resource-dialog-metadata">
                <div>
                  <dt>Source file</dt>
                  <dd>{version?.originalFileName ?? "—"}</dd>
                </div>
                <div>
                  <dt>Source file size</dt>
                  <dd>{fileSize(version?.sourceFileSizeBytes)}</dd>
                </div>
                <div>
                  <dt>Rows</dt>
                  <dd>{version ? number.format(version.rowCount) : "—"}</dd>
                </div>
                <div>
                  <dt>Columns</dt>
                  <dd>{version ? number.format(version.columnCount) : "—"}</dd>
                </div>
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
                  <dt>
                    Stored data size
                    <HelpTooltip
                      label="About stored data size"
                      description="Size of the stored Parquet file used for analysis."
                      icon={Info}
                    />
                  </dt>
                  <dd>{fileSize(version?.parquetFileSizeBytes)}</dd>
                </div>
                <div>
                  <dt>Version</dt>
                  <dd>
                    {version ? number.format(version.versionNumber) : "—"}
                  </dd>
                </div>
              </dl>
            </section>
          </>
        )}
        <DatasetUsageSection usage={usage} />
      </div>
      <div className="aperture-dialog-footer">
        <Button variant="outline" onClick={onClose}>
          Close
        </Button>
      </div>
    </WorkspaceDialog>
  );
}
