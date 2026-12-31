import { useRef, useState } from "react";
import { Button } from "@mantine/core";
import { Trash2 } from "lucide-react";

import { ResourceName } from "../../components/library/ResourceName";
import type { DashboardListItem } from "../../data/types";
import { InlineMessage } from "../../components/feedback/InlineMessage";
import { WorkspaceDialog } from "../../components/overlays/WorkspaceDialog";
import { dashboardDialogMessage } from "./dashboardDialogMessage";

export function DeleteDashboardDialog({
  dashboard,
  onClose,
  onDelete,
}: {
  dashboard: DashboardListItem;
  onClose: () => void;
  onDelete: () => Promise<void>;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<Error>();
  const deleting = useRef(false);

  async function confirmDelete() {
    if (deleting.current) return;
    deleting.current = true;
    setBusy(true);
    setError(undefined);
    try {
      await onDelete();
    } catch (error) {
      setError(error instanceof Error ? error : new Error());
    } finally {
      deleting.current = false;
      setBusy(false);
    }
  }

  return (
    <WorkspaceDialog
      opened
      onClose={onClose}
      size={440}
      busy={busy}
      title="Delete dashboard"
      icon={Trash2}
      tone="destructive"
    >
      <div className="aperture-dialog-scroll dashboard-details">
        <p className="aperture-delete-warning">
          <strong>
            <ResourceName name={dashboard.name} inline focusable />
          </strong>{" "}
          and its widgets will be permanently deleted. Its datasets will remain
          available.
        </p>
        {error && (
          <InlineMessage
            tone="error"
            title="Could not delete dashboard"
            role="alert"
          >
            {dashboardDialogMessage(error)}
          </InlineMessage>
        )}
      </div>
      <div className="aperture-dialog-footer">
        <Button
          variant="outline"
          data-autofocus
          onClick={onClose}
          disabled={busy}
        >
          Cancel
        </Button>
        <Button color="red" loading={busy} onClick={() => void confirmDelete()}>
          Delete dashboard
        </Button>
      </div>
    </WorkspaceDialog>
  );
}
