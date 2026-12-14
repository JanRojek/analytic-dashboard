import { useRef, useState } from "react";
import { Button, TextInput } from "@mantine/core";
import {
  Copy,
  Database,
  Info,
  Layers,
  Pencil,
  Plus,
  Trash2,
} from "lucide-react";

import { InlineMessage } from "../../components/feedback/WorkspaceFeedback";
import { DataFormatIcon } from "../../components/icons/DataFormatIcon";
import { ResourceName } from "../../components/library/ResourceName";
import { RelatedResources } from "../../components/library/RelatedResources";
import { WorkspaceDialog } from "../../components/overlays/WorkspaceDialog";
import { ApiError } from "../../data/api";
import {
  dashboardCopyName,
  normalizeDashboardName,
} from "../../data/dashboardName";
import type { DashboardListItem } from "../../data/types";
import { datasetWorkspacePath } from "../data/datasetLibraryActions";
import { date, number } from "../data/formatters";
import { useDashboard } from "./hooks";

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

function message(error: Error) {
  if (error instanceof ApiError && error.status === 404)
    return "This dashboard is no longer available.";
  if (error instanceof ApiError && error.status === 400) return error.message;
  return "Try again.";
}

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
              {message(error)}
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
              {message(details.error)}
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
            {message(error)}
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
