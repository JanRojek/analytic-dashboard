import type { ReactNode } from "react";
import { Alert, Badge, Loader, Progress, type AlertProps } from "@mantine/core";
import {
  Check,
  CircleCheck,
  CircleHelp,
  CircleX,
  Clock,
  FilePen,
  TriangleAlert,
  type LucideIcon,
} from "lucide-react";

import { feedbackIcons, type FeedbackTone } from "./feedbackIcons";

import "./workspaceFeedback.css";

const resourceStatuses = {
  ready: { label: "Ready", tone: "success", Icon: CircleCheck },
  importing: { label: "Importing", tone: "information", Icon: null },
  pending: { label: "Pending", tone: "neutral", Icon: Clock },
  unknown: { label: "Unknown", tone: "neutral", Icon: CircleHelp },
  "needs-repair": {
    label: "Needs repair",
    tone: "warning",
    Icon: TriangleAlert,
  },
  failed: { label: "Failed", tone: "error", Icon: CircleX },
  draft: { label: "Draft", tone: "neutral", Icon: FilePen },
} as const;

export type ResourceStatusValue = keyof typeof resourceStatuses;

export function ResourceStatus({ status }: { status: ResourceStatusValue }) {
  const { label, tone, Icon } = resourceStatuses[status];

  return (
    <Badge
      radius={4}
      className="aperture-feedback-tone aperture-resource-status"
      data-tone={tone}
      leftSection={
        Icon ? (
          <Icon size={14} strokeWidth={1.75} aria-hidden="true" />
        ) : (
          <Loader
            type="oval"
            size={14}
            color="var(--aperture-feedback-ink)"
            aria-hidden="true"
          />
        )
      }
    >
      {label}
    </Badge>
  );
}

export function InlineMessage({
  tone,
  ...props
}: Pick<AlertProps, "title" | "children" | "role"> & { tone: FeedbackTone }) {
  const Icon = feedbackIcons[tone];

  return (
    <Alert
      {...props}
      icon={<Icon size={20} strokeWidth={1.75} aria-hidden="true" />}
      data-tone={tone}
      className="aperture-feedback-tone aperture-feedback-alert"
    />
  );
}

const saveIndicators = {
  saving: { label: "Saving changes...", tone: undefined, Icon: null },
  saved: { label: "All changes saved.", tone: undefined, Icon: Check },
  unsaved: { label: "Unsaved changes.", tone: "warning", Icon: TriangleAlert },
  failed: { label: "Could not save.", tone: "error", Icon: CircleX },
} as const;

export function SaveIndicator({
  state,
}: {
  state: keyof typeof saveIndicators;
}) {
  const { label, tone, Icon } = saveIndicators[state];

  return (
    <span
      className={
        tone
          ? "aperture-feedback-tone aperture-feedback-detail"
          : "aperture-feedback-detail"
      }
      data-tone={tone}
    >
      {Icon ? (
        <Icon size={16} strokeWidth={1.75} aria-hidden="true" />
      ) : (
        <Loader type="oval" size={16} color="var(--muted)" aria-hidden="true" />
      )}
      {label}
    </span>
  );
}

export function OperationProgress({
  label,
  percent,
}: {
  label: string;
  percent: number;
}) {
  return (
    <Progress
      aria-label={label}
      value={percent}
      color="forest.7"
      size={6}
      radius="xl"
      className="aperture-upload-track"
    />
  );
}

export function OperationStatus({
  title,
  description,
}: {
  title: string;
  description: string;
}) {
  return (
    <div className="aperture-operation">
      <Loader type="oval" size={20} color="forest.7" aria-hidden="true" />
      <div>
        <h3>{title}</h3>
        <p className="muted">{description}</p>
      </div>
    </div>
  );
}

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
