import { useParams } from "react-router-dom";

import { DatasetWorkspace } from "../components/DatasetWorkspace";

export function DatasetPage() {
  const { datasetId = "" } = useParams();

  return (
    <DatasetWorkspace
      key={`${datasetId}`}

      datasetId={datasetId}
    />
  );
}
