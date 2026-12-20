import { useEffect } from "react";
import { Button } from "@mantine/core";
import { useQueryClient } from "@tanstack/react-query";
import { CircleX } from "lucide-react";

import { InlineMessage } from "../../../components/feedback/WorkspaceFeedback";
import { WorkspaceDialog } from "../../../components/overlays/WorkspaceDialog";
import { queryKeys } from "../../../data/queryKeys";
import type { DatasetListItem } from "../../../data/types";
import { useSession } from "../../../session/SessionContext";
import { dateTime } from "../formatters";
import { useImportStatus } from "../hooks";

const currentStatusMessage = {
  Pending: "This import is waiting to start.",
  Running: "This import is currently running.",
  Completed: "This import completed successfully.",
};

export function ImportFailureDialog({
  dataset,
  onClose,
}: {
  dataset: DatasetListItem;
  onClose: () => void;
}) {
  const statusQuery = useImportStatus(dataset.id, true, true);
  const client = useQueryClient();
  const { cacheScope, mode } = useSession();
  const job =
    statusQuery.isSuccess && statusQuery.isFetchedAfterMount
      ? statusQuery.data
      : null;
  const status = job?.status;
  const { sourceFormat } = dataset;

  useEffect(() => {
    if (status && status !== "Failed") {
      void client.invalidateQueries({
        queryKey: queryKeys.datasets.list(cacheScope),
      });
      void client.invalidateQueries({
        queryKey: queryKeys.datasets.detail(cacheScope, dataset.id),
      });
    }
  }, [cacheScope, client, dataset.id, status]);

  return (
    <WorkspaceDialog
      opened
      onClose={onClose}
      size={440}
      title={status === "Failed" ? "Import failed" : "Import status"}
      icon={CircleX}
      tone={status === "Failed" ? "destructive" : "information"}
    >
      <div className="aperture-dialog-scroll dataset-dialog">
        <p>
          <strong>{dataset.name}</strong>
        </p>
        <dl className="aperture-resource-dialog-metadata">
          <div>
            <dt>Source format</dt>
            <dd>{sourceFormat ?? "Unknown format"}</dd>
          </div>
          {status === "Failed" && (
            <div>
              <dt>Failed at</dt>
              <dd>
                {job?.completedAtUtc ? dateTime(job.completedAtUtc) : "—"}
              </dd>
            </div>
          )}
          {job && dataset.currentVersion?.id === job.datasetVersionId && (
            <div>
              <dt>Source file</dt>
              <dd>{dataset.currentVersion.originalFileName}</dd>
            </div>
          )}
        </dl>
        {mode !== "api" ? (
          <p className="muted">Import status is unavailable in the demo.</p>
        ) : statusQuery.isError ? (
          <section className="aperture-resource-dialog-section">
            <InlineMessage
              tone="error"
              title="Could not load import status"
              role="alert"
            >
              Try again to check the latest import status.
            </InlineMessage>
            <Button
              variant="outline"
              onClick={() => void statusQuery.refetch()}
            >
              Try again
            </Button>
          </section>
        ) : !status ? (
          <p className="muted" role="status">
            Checking the latest import status…
          </p>
        ) : status === "Failed" ? (
          <InlineMessage
            tone="error"
            title={
              sourceFormat
                ? `Could not import the ${sourceFormat}`
                : "Could not import the file"
            }
          >
            {sourceFormat
              ? `The server could not complete this ${sourceFormat} import.`
              : "The server could not complete this import."}
          </InlineMessage>
        ) : (
          <p role="status">{currentStatusMessage[status]}</p>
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
