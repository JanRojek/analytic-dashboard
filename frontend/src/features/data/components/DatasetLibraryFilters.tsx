import { useState } from "react";

import {
  LibraryCheckboxFilter,
  LibraryFilters,
} from "../../../components/library/LibraryFilters";
import { updatedLabels } from "../../../components/library/libraryOptions";
import type {
  DatasetQualityFilter,
  DatasetReadiness,
  LastUpdatedRange,
} from "../../../data/types";
import { qualityLabels, statusLabels } from "../datasetLibraryOptions";

type Filters = {
  statuses: DatasetReadiness[];
  quality: DatasetQualityFilter[];
  updated: LastUpdatedRange[];
};

const emptyFilters: Filters = { statuses: [], quality: [], updated: [] };

export function DatasetLibraryFilters({
  filters,
  onChange,
}: {
  filters: Filters;
  onChange: (filters: Filters) => void;
}) {
  const [opened, setOpened] = useState(false);
  const [draft, setDraft] = useState(emptyFilters);

  return (
    <LibraryFilters
      label="Dataset filters"
      opened={opened}
      onChange={setOpened}
      onOpen={() => setDraft(filters)}
      filtered={Object.values(filters).some((values) => values.length > 0)}
      onReset={() => setDraft(emptyFilters)}
      onApply={() => onChange(draft)}
    >
      <div className="dataset-library-filter-groups">
        <LibraryCheckboxFilter
          label="Status"
          labels={statusLabels}
          value={draft.statuses}
          onChange={(statuses) => setDraft({ ...draft, statuses })}
        />
        <LibraryCheckboxFilter
          label="Quality"
          labels={qualityLabels}
          value={draft.quality}
          onChange={(quality) => setDraft({ ...draft, quality })}
        />
        <LibraryCheckboxFilter
          label="Last updated"
          labels={updatedLabels}
          value={draft.updated}
          onChange={(updated) => setDraft({ ...draft, updated })}
        />
      </div>
    </LibraryFilters>
  );
}
