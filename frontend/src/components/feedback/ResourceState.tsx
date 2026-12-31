import type { ReactNode } from "react";
import type { LucideIcon } from "lucide-react";

import "./workspaceFeedback.css";

export function ResourceState({
  Icon,
  tone = "neutral",
  title,
  description,
  action,
}: {
  Icon: LucideIcon;
  tone?: "neutral" | "error";
  title: string;
  description: string;
  action?: ReactNode;
}) {
  return (
    <div className="aperture-state-card">
      <span
        className="aperture-feedback-tone aperture-state-icon"
        data-tone={tone}
      >
        <Icon size={28} strokeWidth={1.75} aria-hidden="true" />
      </span>
      <h3>{title}</h3>
      <p className="muted">{description}</p>
      {action && <div className="aperture-state-action">{action}</div>}
    </div>
  );
}
