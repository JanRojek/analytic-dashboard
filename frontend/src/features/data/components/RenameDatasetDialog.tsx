import { useState } from "react";
import { Button, TextInput } from "@mantine/core";
import { Pencil } from "lucide-react";

import { InlineMessage } from "../../../components/feedback/WorkspaceFeedback";
import { WorkspaceDialog } from "../../../components/overlays/WorkspaceDialog";
import { ApiError } from "../../../data/api";
import { normalizeDatasetName } from "../../../data/datasetName";
import type { DatasetListItem } from "../../../data/types";
import { useRenameDataset } from "../hooks";

export function RenameDatasetDialog({
  dataset,
  onClose,
  onSuccess,
}: {
  dataset: DatasetListItem;
  onClose: () => void;
  onSuccess: () => void;
}) {
  const [value, setValue] = useState(dataset.name);
  const [submitted, setSubmitted] = useState(false);
  const rename = useRenameDataset();
  const { name, error } = normalizeDatasetName(value);

  return (
    <WorkspaceDialog
      opened
      onClose={onClose}
      busy={rename.isPending}
      size={440}
      title="Rename dataset"
      icon={Pencil}
      tone="standard"
    >
      <form
        className="aperture-dialog-form"
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          setSubmitted(true);
          if (!error && name !== dataset.name && !rename.isPending) {
            rename.mutate({ datasetId: dataset.id, name }, { onSuccess });
          }
        }}
      >
        <div className="aperture-dialog-scroll">
          <TextInput
            label="Dataset name"
            description="Up to 200 characters."
            value={value}
            error={submitted ? error : null}
            onChange={(event) => {
              setValue(event.currentTarget.value);
              if (rename.isError) rename.reset();
            }}
            disabled={rename.isPending}
            required
            data-autofocus
          />
          {rename.isError && (
            <InlineMessage
              tone="error"
              title="Could not rename dataset"
              role="alert"
            >
              {rename.error instanceof ApiError && rename.error.status === 404
                ? "This dataset is no longer available."
                : rename.error instanceof ApiError &&
                    rename.error.status === 400
                  ? rename.error.message
                  : "Your changes were not saved. Try again."}
            </InlineMessage>
          )}
        </div>
        <div className="aperture-dialog-footer">
          <Button
            variant="outline"
            onClick={onClose}
            disabled={rename.isPending}
          >
            Cancel
          </Button>
          <Button
            type="submit"
            loading={rename.isPending}
            disabled={!error && name === dataset.name}
          >
            Save changes
          </Button>
        </div>
      </form>
    </WorkspaceDialog>
  );
}
