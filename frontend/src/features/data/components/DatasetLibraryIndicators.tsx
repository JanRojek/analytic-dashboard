import { Tooltip } from "@mantine/core";
import { ChevronRight, CircleCheck, TriangleAlert } from "lucide-react";
import { Link } from "react-router-dom";

import {
  ResourceStatus,
  type ResourceStatusValue,
} from "../../../components/feedback/WorkspaceFeedback";
import type { DatasetListItem, DatasetReadiness } from "../../../data/types";
import { number } from "../formatters";

const statusStyles = {
  Ready: "ready",
  Pending: "pending",
  Importing: "importing",
  Failed: "failed",
  Unknown: "unknown",
} satisfies Record<DatasetReadiness, ResourceStatusValue>;

const issueDescription =
  "This result covers the data quality rules currently supported.";

export function DatasetLibraryQuality({
  dataset,
  href,
}: {
  dataset: DatasetListItem;
  href?: string;
}) {
  if (dataset.status !== "Ready" || !dataset.currentVersion) return "—";

  const issues = dataset.qualityIssueCount;
  if (issues == null) return <span className="muted">Not assessed</span>;
  if (issues === 0)
    return (
      <Tooltip
        label={issueDescription}
        events={{ hover: true, focus: true, touch: false }}
        openDelay={350}
        classNames={{ tooltip: "aperture-help-surface aperture-help-tooltip" }}
        multiline
      >
        <span
          className="dataset-quality aperture-feedback-tone"
          data-tone="success"
          tabIndex={0}
        >
          <CircleCheck size={16} aria-hidden="true" />
          No missing values
        </span>
      </Tooltip>
    );

  const warningClass =
    "dataset-quality dataset-quality-warning aperture-feedback-tone";
  const issueLabel = `${number.format(issues)} ${issues === 1 ? "issue" : "issues"} found`;

  return href ? (
    <Link to={href} className={warningClass} data-tone="warning">
      <TriangleAlert size={14} aria-hidden="true" />
      {issueLabel}
      <ChevronRight size={14} aria-hidden="true" />
    </Link>
  ) : (
    <span className={warningClass} data-tone="warning">
      <TriangleAlert size={14} aria-hidden="true" />
      {issueLabel}
    </span>
  );
}

export function DatasetLibraryStatus({ status }: { status: DatasetReadiness }) {
  return <ResourceStatus status={statusStyles[status]} />;
}
