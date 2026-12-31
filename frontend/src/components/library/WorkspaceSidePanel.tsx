import "./workspaceTable.css";
import type { ReactNode } from "react";

export function WorkspaceSidePanel({ children }: { children: ReactNode }) {
  return (
    <aside aria-label="Corrections" className="workspace-side">
      {children}
    </aside>
  );
}
