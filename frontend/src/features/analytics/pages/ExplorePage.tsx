import { Button } from "@mantine/core";
import { Link, useSearchParams } from "react-router-dom";

import {
  EmptyState,
  ErrorState,
  LoadingState,
  PageHeading,
} from "../../../components/Feedback";
import { Icon } from "../../../components/Icon";
import { useDataset, useDatasets, useDatasetProfile } from "../../data/hooks";
import { useSession } from "../../../session/SessionContext";
import { editorScope, readExploration } from "../../../mocks/editor";

import { DatasetSelect } from "../../data/components/DatasetSelect";

import { ExplorationWorkspace } from "../components/ExplorationWorkspace";

export function ExplorePage() {
  const { mode, session } = useSession();
  const [params, setParams] = useSearchParams();

  const scope = editorScope(mode, session?.user.id || "");
  const draft = readExploration(scope);
  const selected = params.get("dataset") || draft?.datasetId;
  const datasets = useDatasets({ readyOnly: true }, !selected);
  const datasetId =
    selected ||
    datasets.data?.items.find((item) => item.currentVersion)?.id ||
    "";
  const detail = useDataset(datasetId, Boolean(datasetId));
  const dataset = detail.data;
  const datasetSelector = (
    <DatasetSelect
      value={datasetId || null}
      onChange={(id) => setParams({ dataset: id })}
    />
  );

  const profile = useDatasetProfile(
    dataset?.id ?? "",
    Boolean(dataset?.currentVersion),
  );

  return (
    <div className="page-content page-content-wide analytics-page">
      <PageHeading
        eyebrow="FROM DATA TO INSIGHT"
        title="Ask your data a question."
        description="Start with a comparison. Shape it into a chart. Give it a place on your dashboard."
      />

      {(!selected && datasets.isPending) ||
      (Boolean(datasetId) && detail.isPending) ? (
        <LoadingState />
      ) : detail.isError ? (
        <>
          {datasetSelector}
          <ErrorState
            error={detail.error}
            retry={() => void detail.refetch()}
          />
        </>
      ) : !selected && datasets.isError ? (
        <ErrorState error={datasets.error} retry={() => datasets.refetch()} />
      ) : !dataset?.currentVersion ? (
        <>
          {datasetSelector}
          <EmptyState
            icon="chart"
            title="Choose a ready dataset"
            description="Browse the dataset pages above, or import a new source. Datasets still being imported cannot be explored yet."
            action={
              <Button component={Link} to={`/data`}>
                Go to data <Icon name="arrow" />
              </Button>
            }
          />
        </>
      ) : profile.isPending ? (
        <LoadingState label="Reading the dataset columns…" />
      ) : profile.isError ? (
        <ErrorState error={profile.error} retry={() => profile.refetch()} />
      ) : (
        <ExplorationWorkspace
          key={`${scope}:${dataset.id}:${dataset.currentVersion?.id}`}

          scope={scope}
          dataset={dataset}
          datasetSelector={datasetSelector}
          profile={profile.data}
        />
      )}
    </div>
  );
}
