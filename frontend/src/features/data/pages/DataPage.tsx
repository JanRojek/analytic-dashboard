import { useEffect, useRef, useState } from "react";
import { Button, Group, Select, Tabs, TextInput } from "@mantine/core";
import { useDebouncedValue } from "@mantine/hooks";
import { createNotificationsStore } from "@mantine/notifications";
import { CircleX, Database, Layers, Plus, Search } from "lucide-react";
import { useSearchParams } from "react-router-dom";

import { showToast } from "../../../components/feedback/showToast";
import { WorkspaceNotifications } from "../../../components/feedback/WorkspaceNotifications";
import { ResourceState } from "../../../components/feedback/ResourceState";
import {
  COLLECTION_PAGE_SIZES,
  DEFAULT_PAGE_SIZE,
  normalizePagination,
} from "../../../data/pagination";
import type {
  DatasetListItem,
  DatasetQualityFilter,
  DatasetReadiness,
  DatasetSort,
  LastUpdatedRange,
} from "../../../data/types";
import { LibraryFilterChip } from "../../../components/library/LibraryFilterChip";
import { updatedLabels } from "../../../components/library/libraryOptions";
import { LibraryLoading } from "../../../components/library/LibraryLoading";
import { LibraryPagination } from "../../../components/library/LibraryPagination";
import { DatasetLibraryFilters } from "../components/DatasetLibraryFilters";
import { DatasetLibraryTable } from "../components/DatasetLibraryTable";
import { DatasetDetailsDialog } from "../components/DatasetDetailsDialog";
import { DeleteDatasetDialog } from "../components/DeleteDatasetDialog";
import { ImportFailureDialog } from "../components/ImportFailureDialog";
import { RenameDatasetDialog } from "../components/RenameDatasetDialog";
import type { DatasetAction } from "../datasetLibraryActions";
import { ImportDataDialog } from "../components/ImportDataDialog";
import { qualityLabels, statusLabels } from "../datasetLibraryOptions";
import { useDatasets } from "../hooks";
import { useSession } from "../../../session/SessionContext";

const sortLabels = {
  Newest: "Newest first",
  LastUpdated: "Last updated",
  Oldest: "Oldest first",
  NameAscending: "Name A–Z",
  NameDescending: "Name Z–A",
  MostRows: "Most rows",
  FewestRows: "Fewest rows",
  MostIssues: "Most issues",
} satisfies Record<DatasetSort, string>;

export function DataPage() {
  const { cacheScope } = useSession();
  const [importOpen, setImportOpen] = useState(false);
  const [selection, setSelection] = useState<{
    action: DatasetAction;
    dataset: DatasetListItem;
    trigger: HTMLButtonElement;
  } | null>(null);
  const importButton = useRef<HTMLButtonElement>(null);
  const focusAfterClose = useRef<HTMLButtonElement | null>(null);
  const [toastStore] = useState(createNotificationsStore);
  const [params, setParams] = useSearchParams();

  const pagination = normalizePagination({
    page: Number(params.get("page") ?? 1),
    pageSize: Number(params.get("pageSize") ?? DEFAULT_PAGE_SIZE),
  });
  const tab = params.get("tab");
  const datasetType = tab === "Original" || tab === "Prepared" ? tab : "All";
  const sortParam = params.get("sort") ?? "";
  const sort = Object.hasOwn(sortLabels, sortParam)
    ? (sortParam as DatasetSort)
    : "Newest";
  const search = params.get("search") ?? "";
  const statuses = [...new Set(params.getAll("status"))].filter(
    (value): value is DatasetReadiness => Object.hasOwn(statusLabels, value),
  );
  const quality = [...new Set(params.getAll("quality"))].filter(
    (value): value is DatasetQualityFilter =>
      Object.hasOwn(qualityLabels, value),
  );

  const updated = [...new Set(params.getAll("updated"))].filter(
    (value): value is LastUpdatedRange => Object.hasOwn(updatedLabels, value),
  );

  const [debouncedSearch] = useDebouncedValue(search, 300);
  const searching = search.trim() !== debouncedSearch.trim();
  const datasets = useDatasets(
    {
      ...pagination,
      search: debouncedSearch,
      statuses,
      quality,
      updated,
      sort,
      datasetType,
    },
    !searching,
    { keepPreviousPage: true, pollImports: true },
  );
  const result = datasets.data;
  const showingPreviousResults =
    Boolean(result) && (searching || datasets.isPlaceholderData);
  const updating = searching || datasets.isFetching;
  const selectedDataset = selection
    ? (!showingPreviousResults &&
        result?.items.find(({ id }) => id === selection.dataset.id)) ||
      selection.dataset
    : null;
  const hasFilters =
    statuses.length > 0 || quality.length > 0 || updated.length > 0;
  const filtered = Boolean(search.trim() || hasFilters);

  useEffect(() => {
    if (!result || showingPreviousResults || updating || datasets.isError)
      return;
    if (
      params.get("page") === String(result.page) &&
      params.get("pageSize") === String(result.pageSize)
    )
      return;

    setParams(
      (current) => {
        const next = new URLSearchParams(current);
        next.set("page", String(result.page));
        next.set("pageSize", String(result.pageSize));
        return next;
      },
      { replace: true },
    );
  }, [
    result,
    params,
    setParams,
    showingPreviousResults,
    updating,
    datasets.isError,
  ]);

  function changeOption(key: string, value: string, replace = false) {
    setParams(
      (current) => {
        const next = new URLSearchParams(current);
        if (value) next.set(key, value);
        else next.delete(key);
        next.set("page", "1");
        return next;
      },
      { replace },
    );
  }

  function applyFilters(
    filters: {
      statuses: DatasetReadiness[];
      quality: DatasetQualityFilter[];
      updated: LastUpdatedRange[];
    },
    clearSearch = false,
  ) {
    setParams((current) => {
      const next = new URLSearchParams(current);
      next.delete("status");
      next.delete("quality");
      next.delete("updated");
      if (clearSearch) next.delete("search");
      for (const status of filters.statuses) next.append("status", status);
      for (const value of filters.quality) next.append("quality", value);
      for (const value of filters.updated) next.append("updated", value);
      next.set("page", "1");
      return next;
    });
  }

  useEffect(() => {
    if (selection || !focusAfterClose.current) return;

    const trigger = focusAfterClose.current;
    focusAfterClose.current = null;
    const target = trigger.isConnected ? trigger : importButton.current;
    target?.focus({ preventScroll: true });
  }, [selection]);

  function selectAction(
    action: DatasetAction,
    dataset: DatasetListItem,
    trigger: HTMLButtonElement,
  ) {
    if (!showingPreviousResults) setSelection({ action, dataset, trigger });
  }

  function closeDialog() {
    focusAfterClose.current = selection?.trigger ?? null;
    setSelection(null);
  }

  function completeAction(title: string) {
    closeDialog();
    showToast(toastStore, { tone: "success", title });
  }

  function changePage(page: number) {
    setParams((current) => {
      const next = new URLSearchParams(current);
      next.set("page", String(page));
      return next;
    });
  }

  const pageSize = pagination.pageSize;
  const pageSizes = [...new Set([...COLLECTION_PAGE_SIZES, pageSize])]
    .sort((a, b) => a - b)
    .map((size) => ({ value: String(size), label: `${size} per page` }));

  return (
    <div className="page-content aperture-library-page dataset-library">
      <header className="aperture-library-heading aperture-library-title">
        <h1>
          <Database size={28} strokeWidth={1.75} aria-hidden="true" />
          Data
        </h1>
        {datasetType !== "Prepared" && (
          <Button
            ref={importButton}
            leftSection={<Plus size={18} />}
            onClick={() => setImportOpen(true)}
          >
            Import data
          </Button>
        )}
      </header>

      <Tabs
        value={datasetType}
        onChange={(value) =>
          changeOption("tab", value === "All" ? "" : (value ?? ""))
        }
        className="aperture-library-tabs dataset-library-tabs"
      >
        <Tabs.List aria-label="Dataset library views">
          <Tabs.Tab value="All">All datasets</Tabs.Tab>
          <Tabs.Tab value="Original">Original</Tabs.Tab>
          <Tabs.Tab value="Prepared">Prepared</Tabs.Tab>
        </Tabs.List>

        <Tabs.Panel value={datasetType} className="aperture-library-panel">
          <div className="aperture-library-toolbar">
            <TextInput
              placeholder="Search datasets…"
              aria-label="Search datasets"
              value={search}
              leftSection={<Search size={16} aria-hidden="true" />}
              onChange={(event) =>
                changeOption("search", event.currentTarget.value, true)
              }
            />
            <Group gap={8} className="dataset-library-toolbar-actions">
              <DatasetLibraryFilters
                filters={{ statuses, quality, updated }}
                onChange={applyFilters}
              />
              <Select
                aria-label="Sort datasets"
                className="dataset-library-sort"
                value={sort}
                data={Object.entries(sortLabels).map(([value, label]) => ({
                  value,
                  label,
                }))}
                allowDeselect={false}
                onChange={(value) =>
                  value && changeOption("sort", value === "Newest" ? "" : value)
                }
              />
              <Select
                aria-label="Datasets per page"
                className="dataset-library-page-size"
                value={String(pageSize)}
                data={pageSizes}
                allowDeselect={false}
                onChange={(value) => value && changeOption("pageSize", value)}
              />
            </Group>
          </div>

          {hasFilters && (
            <Group gap={8} aria-label="Active filters" role="group">
              {statuses.map((status) => (
                <LibraryFilterChip
                  key={status}
                  label={statusLabels[status]}
                  onRemove={() =>
                    applyFilters({
                      statuses: statuses.filter((value) => value !== status),
                      quality,
                      updated,
                    })
                  }
                />
              ))}
              {quality.map((value) => (
                <LibraryFilterChip
                  key={value}
                  label={qualityLabels[value]}
                  onRemove={() =>
                    applyFilters({
                      statuses,
                      quality: quality.filter((item) => item !== value),
                      updated,
                    })
                  }
                />
              ))}
              {updated.map((value) => (
                <LibraryFilterChip
                  key={value}
                  label={updatedLabels[value]}
                  onRemove={() =>
                    applyFilters({
                      statuses,
                      quality,
                      updated: updated.filter((item) => item !== value),
                    })
                  }
                />
              ))}
              <Button
                variant="subtle"
                size="sm"
                onClick={() =>
                  applyFilters({ statuses: [], quality: [], updated: [] })
                }
              >
                Clear all
              </Button>
            </Group>
          )}

          <div className="aperture-library-results dataset-library-results">
            {updating && (
              <LibraryLoading
                previous={showingPreviousResults}
                resource="datasets"
              />
            )}
            {!result && (searching || datasets.isPending) ? (
              <DatasetLibraryTable onAction={selectAction} />
            ) : datasets.isError && !searching ? (
              <ResourceState
                Icon={CircleX}
                tone="error"
                title="Could not load datasets"
                description="Try again to load your datasets."
                action={
                  <Button
                    variant="outline"
                    onClick={() => void datasets.refetch()}
                  >
                    Try again
                  </Button>
                }
              />
            ) : showingPreviousResults &&
              !result?.totalCount ? null : !result?.totalCount && filtered ? (
              <ResourceState
                Icon={Search}
                title="No matching datasets"
                description="Try a different search term or adjust your filters."
                action={
                  <Button
                    variant="outline"
                    onClick={() =>
                      applyFilters(
                        { statuses: [], quality: [], updated: [] },
                        true,
                      )
                    }
                  >
                    Clear filters
                  </Button>
                }
              />
            ) : !result?.totalCount && datasetType === "Prepared" ? (
              <ResourceState
                Icon={Layers}
                title="No prepared datasets yet"
                description="Datasets you prepare will appear here."
              />
            ) : !result?.totalCount ? (
              <ResourceState
                Icon={Database}
                title="No datasets yet"
                description="Choose a file to start your first import."
                action={
                  <Button onClick={() => setImportOpen(true)}>
                    Import data
                  </Button>
                }
              />
            ) : (
              <>
                <DatasetLibraryTable
                  items={result.items}
                  showingPreviousResults={showingPreviousResults}
                  onAction={selectAction}
                />
                <LibraryPagination
                  result={result}
                  previous={showingPreviousResults}
                  resource="datasets"
                  label="Dataset pagination"
                  onChange={changePage}
                />
              </>
            )}
          </div>
        </Tabs.Panel>
      </Tabs>

      <ImportDataDialog
        key={cacheScope}
        opened={importOpen}
        onClose={() => setImportOpen(false)}
      />
      {selectedDataset && selection?.action === "rename" && (
        <RenameDatasetDialog
          dataset={selectedDataset}
          onClose={closeDialog}
          onSuccess={() => completeAction("Dataset renamed")}
        />
      )}
      {selectedDataset && selection?.action === "details" && (
        <DatasetDetailsDialog dataset={selectedDataset} onClose={closeDialog} />
      )}
      {selectedDataset && selection?.action === "delete" && (
        <DeleteDatasetDialog
          dataset={selectedDataset}
          onClose={closeDialog}
          onSuccess={() => completeAction("Dataset deleted")}
        />
      )}
      {selectedDataset && selection?.action === "import-error" && (
        <ImportFailureDialog dataset={selectedDataset} onClose={closeDialog} />
      )}
      <WorkspaceNotifications store={toastStore} />
    </div>
  );
}
