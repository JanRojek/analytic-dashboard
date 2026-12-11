import { Button } from "@mantine/core";
import { useQueryClient } from "@tanstack/react-query";
import { Trash2 } from "lucide-react";

import { InlineMessage } from "../../../components/feedback/WorkspaceFeedback";
import { ResourceName } from "../../../components/library/ResourceName";
import { WorkspaceDialog } from "../../../components/overlays/WorkspaceDialog";
import { ApiError } from "../../../data/api";
import { queryKeys } from "../../../data/queryKeys";
import type { DatasetListItem } from "../../../data/types";
import { useSession } from "../../../session/SessionContext";
import { hasActiveImport } from "../datasetLibraryActions";
import { useDatasetUsage, useDeleteDataset } from "../hooks";
import { DatasetUsageSection } from "./DatasetUsageSection";

export function DeleteDatasetDialog({
  dataset,
  onClose,
  onSuccess,
}: {
  dataset: DatasetListItem;
  onClose: () => void;
  onSuccess: () => void;
}) {
  const remove = useDeleteDataset();
  const usage = useDatasetUsage(dataset.id, true);
  const client = useQueryClient();
  const { cacheScope } = useSession();
  const active =
    hasActiveImport(dataset) ||
    (remove.error instanceof ApiError &&
      remove.error.status === 409 &&
      remove.error.code === "dataset_import_in_progress");
  const unavailable =
    remove.error instanceof ApiError && remove.error.status === 404;
  const canDelete =
    usage.isSuccess &&
    usage.isFetchedAfterMount &&
    !usage.isFetching &&
    !active &&
    !unavailable;
  const hasUsage =
    usage.isSuccess && !usage.isFetching && Boolean(usage.data?.length);

  return (
    <WorkspaceDialog
      opened
      onClose={onClose}
      busy={remove.isPending}
      size={440}
      title="Delete dataset?"
      icon={Trash2}
      tone="destructive"
    >
      <div className="aperture-dialog-scroll dataset-dialog">
        <p className="aperture-delete-warning">
          <strong>
            <ResourceName name={dataset.name} inline focusable />
          </strong>{" "}
          and its data will be permanently deleted. This action cannot be
          undone.
        </p>
        {hasUsage && (
          <InlineMessage
            tone="warning"
            title="Dashboard widgets will lose access to this dataset"
          >
            Their configuration and layout will be preserved.
          </InlineMessage>
        )}
        <DatasetUsageSection usage={usage} />
        {active ? (
          <InlineMessage
            tone="warning"
            title="Dataset import in progress"
            role="alert"
          >
            Close this dialog and try again after the import finishes.
          </InlineMessage>
        ) : remove.isError ? (
          <InlineMessage
            tone="error"
            title="Could not delete dataset"
            role="alert"
          >
            {unavailable
              ? "This dataset is no longer available."
              : "Try again to delete this dataset."}
          </InlineMessage>
        ) : null}
      </div>
      <div className="aperture-dialog-footer">
        <Button
          variant="outline"
          data-autofocus
          onClick={onClose}
          disabled={remove.isPending}
        >
          Cancel
        </Button>
        <Button
          color="red"
          loading={remove.isPending}
          disabled={!canDelete}
          onClick={() => {
            if (!canDelete || remove.isPending) return;
            remove.mutate(dataset.id, {
              onSuccess,
              onError: (error) => {
                if (
                  error instanceof ApiError &&
                  (error.status === 409 || error.status === 404)
                ) {
                  void client.invalidateQueries({
                    queryKey: queryKeys.datasets.list(cacheScope),
                  });
                }
              },
            });
          }}
        >
          Delete dataset
        </Button>
      </div>
    </WorkspaceDialog>
  );
}
