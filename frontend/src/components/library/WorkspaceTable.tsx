import "./workspaceTable.css";
import { Table } from "@mantine/core";
import type { ReactNode } from "react";
import { analyticalTableProps } from "../../theme/library";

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
