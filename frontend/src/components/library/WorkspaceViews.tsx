import "./workspaceTable.css";
import { Tabs, Table } from "@mantine/core";
import type { ReactNode } from "react";
import { analyticalTableProps } from "../../theme/library";
const views = ["Data preview", "Columns", "Corrections"] as const;
export type WorkspaceView = (typeof views)[number];
export function WorkspaceViews({
  value,
  onChange,
}: {
  value: WorkspaceView;
  onChange: (value: WorkspaceView) => void;
}) {
  return (
    <Tabs
      className="aperture-library-tabs"
      value={value}
      onChange={(v) => {
        const next = views.find((view) => view === v);
        if (next) onChange(next);
      }}
    >
      <Tabs.List aria-label="Workspace views">
        {views.map((view) => (
          <Tabs.Tab key={view} value={view}>
            {view}
          </Tabs.Tab>
        ))}
      </Tabs.List>
    </Tabs>
  );
}
export function WorkspaceTable({
  children,
  label,
}: {
  children: ReactNode;
  label: string;
}) {
  return (
    <div className="workspace-table-scroll" tabIndex={0} aria-label={label}>
      <Table {...analyticalTableProps}>{children}</Table>
    </div>
  );
}
export function CellValue({ value }: { value: string | null | undefined }) {
  return value == null || value === "" ? (
    <span className="null-value">{value == null ? "NULL" : "Empty text"}</span>
  ) : (
    <span title={value}>{value}</span>
  );
}

export function WorkspaceSidePanel({ children }: { children: ReactNode }) {
  return (
    <aside aria-label="Corrections" className="workspace-side">
      {children}
    </aside>
  );
}
export function WorkspaceHeading({
  title,
  icon,
  actions,
}: {
  title: string;
  icon: ReactNode;
  actions: ReactNode;
}) {
  return (
    <header className="workspace-heading aperture-library-heading aperture-library-title">
      <h1>
        {icon}
        {title}
      </h1>
      <div className="workspace-actions">{actions}</div>
    </header>
  );
}
