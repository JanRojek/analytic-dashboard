import { useEffect, useState } from "react";
import { Button, FileButton } from "@mantine/core";
import { CircleX, Database, Search } from "lucide-react";

import {
  DashboardCardSkeleton,
  ResourceTableSkeleton,
} from "../components/feedback/LoadingSkeletons";
import { ResourceState } from "../components/feedback/WorkspaceFeedback";

function SkeletonExamples() {
  return (
    <section className="pg-section" aria-labelledby="pg-skeletons">
      <h2 id="pg-skeletons">Loading skeletons</h2>
      <div className="pg-skeleton-grid">
        <div>
          <h3>Resource table</h3>
          <ResourceTableSkeleton />
        </div>
        <div>
          <h3>Dashboard card</h3>
          <DashboardCardSkeleton />
        </div>
      </div>
    </section>
  );
}

export function ResourceStateExamples() {
  const [fileName, setFileName] = useState("");
  const [filtersCleared, setFiltersCleared] = useState(false);
  const [retrying, setRetrying] = useState(false);
  const [retryMessage, setRetryMessage] = useState("");

  useEffect(() => {
    if (!retrying) return;

    const timer = window.setTimeout(() => {
      setRetrying(false);
      setRetryMessage("Datasets are still unavailable in this example.");
    }, 750);

    return () => window.clearTimeout(timer);
  }, [retrying]);

  return (
    <>
      <SkeletonExamples />

      <section className="pg-section" aria-labelledby="pg-resource-states">
        <h2 id="pg-resource-states">Empty, no results and error states</h2>
        <div className="pg-state-grid">
          <ResourceState
            Icon={Database}
            title="No datasets yet"
            description="Import a data source to start exploring your data and building dashboards."
            action={
              <>
                <FileButton
                  accept=".csv,text/csv"
                  onChange={(file) => setFileName(file?.name ?? "")}
                >
                  {(props) => <Button {...props}>Import data</Button>}
                </FileButton>
                {fileName && (
                  <p role="status">{fileName} selected for the demo.</p>
                )}
              </>
            }
          />
          <ResourceState
            Icon={Search}
            title={filtersCleared ? "Datasets found" : "No matching datasets"}
            description={
              filtersCleared
                ? "Filters cleared. Sales 2026 is visible again."
                : "Try a different search term or adjust your filters."
            }
            action={
              <Button
                variant="outline"
                onClick={() => setFiltersCleared(!filtersCleared)}
              >
                {filtersCleared ? "Restore filters" : "Clear filters"}
              </Button>
            }
          />
          <ResourceState
            Icon={CircleX}
            tone="error"
            title="Could not load datasets"
            description="The server could not complete your request."
            action={
              <>
                <Button
                  variant="outline"
                  loading={retrying}
                  aria-busy={retrying}
                  onClick={() => {
                    setRetryMessage("");
                    setRetrying(true);
                  }}
                >
                  Try again
                </Button>
                {retryMessage && <p role="status">{retryMessage}</p>}
              </>
            }
          />
        </div>
      </section>
    </>
  );
}
