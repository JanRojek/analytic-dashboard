import "./workspaceTable.css";
import type { ReactNode } from "react";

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
