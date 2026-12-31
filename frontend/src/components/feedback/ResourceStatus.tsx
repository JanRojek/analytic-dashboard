import { Badge, Loader } from "@mantine/core";
import { CircleCheck, CircleHelp, CircleX, Clock, FilePen, TriangleAlert } from "lucide-react";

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
