import { Button, Tooltip } from "@mantine/core";

import { Icon } from "../../../components/Icon";

type DashboardWorkspaceHeaderProps = {
  dashboardName: string;
  editing: boolean;
  dirty: boolean;
  saveStatus: string;
  onBack: () => void;
  onPreview: () => void;
  onEdit: () => void;
};

export function DashboardWorkspaceHeader({
  dashboardName,
  editing,
  dirty,
  saveStatus,
  onBack,
  onPreview,
  onEdit,
}: DashboardWorkspaceHeaderProps) {
  return (
    <header className="canvas-header">
      <button
        type="button"
        className="canvas-back"
        onClick={onBack}
        aria-label="Back to dashboards"
      >
        <Icon name="back" size={16} />
        <span>Dashboards</span>
      </button>

      <div className="canvas-document-name">
        <Icon name="dashboard" size={17} />
        <strong>{dashboardName}</strong>
        <span className="canvas-mode-label">
          {editing ? "Editor" : "Presentation"}
        </span>
      </div>

      <div className="canvas-actions">
        {editing ? (
          <>
            <span className="canvas-save-status" role="status">
              <span
                className={dirty ? "save-indicator unsaved" : "save-indicator"}
              />
              {saveStatus}
            </span>

            <Tooltip label="View your saved dashboard">
              <Button
                variant="default"
                size="sm"
                leftSection={<Icon name="eye" size={16} />}
                onClick={onPreview}
              >
                Preview
              </Button>
            </Tooltip>
          </>
        ) : (
          <Button
            variant="default"
            leftSection={<Icon name="edit" size={16} />}
            onClick={onEdit}
          >
            Edit dashboard
          </Button>
        )}
      </div>
    </header>
  );
}
