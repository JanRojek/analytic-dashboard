import { ResourceStatus, type ResourceStatusValue } from "../../../components/feedback/ResourceStatus";
import type { DatasetReadiness } from "../../../data/types";

const statusStyles = {
  Ready: "ready",
  Pending: "pending",
  Importing: "importing",
  Failed: "failed",
  Unknown: "unknown",
} satisfies Record<DatasetReadiness, ResourceStatusValue>;

export function DatasetLibraryStatus({ status }: { status: DatasetReadiness }) {
  return <ResourceStatus status={statusStyles[status]} />;
}
