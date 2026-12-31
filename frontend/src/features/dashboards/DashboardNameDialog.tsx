import { useRef, useState } from "react";
import { Button, TextInput } from "@mantine/core";
import { Copy, Pencil, Plus } from "lucide-react";

import { dashboardCopyName, normalizeDashboardName } from "../../data/dashboardName";
import { InlineMessage } from "../../components/feedback/InlineMessage";
import { WorkspaceDialog } from "../../components/overlays/WorkspaceDialog";
import { dashboardDialogMessage } from "./dashboardDialogMessage";

const nameActions = {
  create: {
    title: "Create dashboard",
    action: "Create dashboard",
    failure: "Could not create dashboard",
    icon: Plus,
  },
  rename: {
    title: "Rename dashboard",
    action: "Save changes",
    failure: "Could not rename dashboard",
    icon: Pencil,
  },
  duplicate: {
    title: "Duplicate dashboard",
    action: "Duplicate",
    failure: "Could not duplicate dashboard",
    icon: Copy,
  },
};

export function DashboardNameDialog({
  action,
  currentName = "",
  onClose,
  onSave,
}: {
  action: keyof typeof nameActions;
  currentName?: string;
  onClose: () => void;
  onSave: (name: string) => Promise<void>;
}) {
  const { title, action: actionLabel, failure, icon } = nameActions[action];
  const [value, setValue] = useState(() =>
    action === "duplicate" ? dashboardCopyName(currentName) : currentName,
  );
  const [submitted, setSubmitted] = useState(false);
  const [error, setError] = useState<Error>();
  const [busy, setBusy] = useState(false);
  const saving = useRef(false);
  const { name, error: validation } = normalizeDashboardName(value);
  const unchanged = action === "rename" && name === currentName;

  async function submit() {
    setSubmitted(true);
    if (saving.current || validation || unchanged) return;
    saving.current = true;
    setBusy(true);
    setError(undefined);
    try {
      await onSave(name);
    } catch (error) {
      setError(error instanceof Error ? error : new Error());
    } finally {
      saving.current = false;
      setBusy(false);
    }
  }

  return (
    <WorkspaceDialog
      opened
      onClose={onClose}
      busy={busy}
      size={440}
      title={title}
      icon={icon}
      tone="standard"
    >
      <form
        className="aperture-dialog-form"
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          void submit();
        }}
      >
        <div className="aperture-dialog-scroll">
          {action === "duplicate" && (
            <p className="muted">
              The layout and widgets will be copied. Both dashboards will use
              the same datasets.
            </p>
          )}
          <TextInput
            label="Dashboard name"
            description="Up to 100 characters."
            required
            data-autofocus
            disabled={busy}
            value={value}
            error={submitted ? validation : undefined}
            onChange={(event) => {
              setValue(event.currentTarget.value);
              setError(undefined);
            }}
          />
          {error && (
            <InlineMessage tone="error" title={failure} role="alert">
              {dashboardDialogMessage(error)}
            </InlineMessage>
          )}
        </div>
        <div className="aperture-dialog-footer">
          <Button variant="outline" onClick={onClose} disabled={busy}>
            Cancel
          </Button>
          <Button type="submit" disabled={unchanged} loading={busy}>
            {actionLabel}
          </Button>
        </div>
      </form>
    </WorkspaceDialog>
  );
}
