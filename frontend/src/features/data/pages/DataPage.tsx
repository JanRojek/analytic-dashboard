import { useEffect, useState } from "react";
import {
  Button,
  Group,
  Loader,
  Modal,
  Pagination,
  Select,
  Tabs,
  TextInput,
} from "@mantine/core";
import { useDebouncedValue } from "@mantine/hooks";
import { CircleX, Database, Layers, Plus, Search } from "lucide-react";
import { useSearchParams } from "react-router-dom";

import { ErrorState } from "../../../components/Feedback";
import { ResourceState } from "../../../components/feedback/WorkspaceFeedback";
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
} from "../../../data/types";
import { libraryPaginationProps } from "../../../theme/library";
import {
  DatasetLibraryFilterChip,
  DatasetLibraryFilters,
} from "../components/DatasetLibraryFilters";
import { DatasetLibraryTable } from "../components/DatasetLibraryTable";
import { ImportDataDialog } from "../components/ImportDataDialog";
import { qualityLabels, statusLabels } from "../datasetLibraryOptions";
import { number } from "../formatters";
import { useDatasets, useDeleteDataset } from "../hooks";

const sortLabels = {
  Newest: "Newest first",
  Oldest: "Oldest first",
  NameAscending: "Name A–Z",
  NameDescending: "Name Z–A",
  MostRows: "Most rows",
  FewestRows: "Fewest rows",
  MostIssues: "Most issues",
} satisfies Record<DatasetSort, string>;

function DatasetLibraryLoading({ previous }: { previous: boolean }) {
  const [visible, setVisible] = useState(false);

  useEffect(() => {
    const timeout = window.setTimeout(() => setVisible(true), 200);
    return () => window.clearTimeout(timeout);
  }, []);

  if (!visible) return null;

  return (
    <span className="dataset-library-loading" role="status">
      <Loader size={12} type="oval" color="forest.7" aria-hidden="true" />
      {previous
        ? "Showing previous results while updating…"
        : "Updating datasets…"}
    </span>
  );
}

export function DataPage() {
  const [importOpen, setImportOpen] = useState(false);
  const [deleting, setDeleting] = useState<DatasetListItem | null>(null);
  const [params, setParams] = useSearchParams();
  const remove = useDeleteDataset();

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

  const [debouncedSearch] = useDebouncedValue(search, 300);
  const searching = search.trim() !== debouncedSearch.trim();
  const datasets = useDatasets(
    {
      ...pagination,
      search: debouncedSearch,
      statuses,
      quality,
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
  const hasFilters = statuses.length > 0 || quality.length > 0;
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
    filters: { statuses: DatasetReadiness[]; quality: DatasetQualityFilter[] },
    clearSearch = false,
  ) {
    setParams((current) => {
      const next = new URLSearchParams(current);
      next.delete("status");
      next.delete("quality");
      if (clearSearch) next.delete("search");
      for (const status of filters.statuses) next.append("status", status);
      for (const value of filters.quality) next.append("quality", value);
      next.set("page", "1");
      return next;
    });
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
    <div className="page-content dataset-library">
      <header className="aperture-library-heading dataset-library-heading">
        <h1>
          <Database size={28} strokeWidth={1.75} aria-hidden="true" />
          Data
        </h1>
        <Button
          leftSection={<Plus size={18} />}
          onClick={() => setImportOpen(true)}
        >
          Import data
        </Button>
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
                filters={{ statuses, quality }}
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
                <DatasetLibraryFilterChip
                  key={status}
                  label={statusLabels[status]}
                  onRemove={() =>
                    applyFilters({
                      statuses: statuses.filter((value) => value !== status),
                      quality,
                    })
                  }
                />
              ))}
              {quality.map((value) => (
                <DatasetLibraryFilterChip
                  key={value}
                  label={qualityLabels[value]}
                  onRemove={() =>
                    applyFilters({
                      statuses,
                      quality: quality.filter((item) => item !== value),
                    })
                  }
                />
              ))}
              <Button
                variant="subtle"
                size="sm"
                onClick={() => applyFilters({ statuses: [], quality: [] })}
              >
                Clear all
              </Button>
            </Group>
          )}

          <div className="dataset-library-results">
            {updating && (
              <DatasetLibraryLoading previous={showingPreviousResults} />
            )}
            {!result && (searching || datasets.isPending) ? (
              <DatasetLibraryTable onDelete={setDeleting} />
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
                      applyFilters({ statuses: [], quality: [] }, true)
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
                description="Import a CSV file to get started."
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
                  onDelete={(dataset) => {
                    remove.reset();
                    setDeleting(dataset);
                  }}
                />
                <footer className="aperture-library-footer">
                  <span className="muted">
                    {showingPreviousResults && "Previous results · "}
                    Showing{" "}
                    {number.format((result.page - 1) * result.pageSize + 1)}–
                    {number.format(
                      Math.min(
                        result.page * result.pageSize,
                        result.totalCount,
                      ),
                    )}{" "}
                    of {number.format(result.totalCount)} datasets
                  </span>
                  <Pagination
                    {...libraryPaginationProps}
                    total={result.totalPages}
                    value={result.page}
                    onChange={changePage}
                    disabled={showingPreviousResults}
                    aria-label="Dataset pagination"
                  />
                </footer>
              </>
            )}
          </div>
        </Tabs.Panel>
      </Tabs>

      <ImportDataDialog
        opened={importOpen}
        onClose={() => setImportOpen(false)}
      />
      <Modal
        opened={!!deleting}
        onClose={() => {
          if (!remove.isPending) setDeleting(null);
        }}
        title="Delete this dataset?"
        centered
        closeOnClickOutside={!remove.isPending}
        closeOnEscape={!remove.isPending}
        withCloseButton={!remove.isPending}
      >
        <p className="data-dialog-description">
          “{deleting?.name}” and its data will be permanently removed. This
          cannot be undone. If dashboard widgets use this dataset, they will
          keep their layout and settings but lose their data source.
        </p>
        {remove.error && <ErrorState error={remove.error} />}
        <div className="dialog-footer">
          <Button
            variant="default"
            disabled={remove.isPending}
            onClick={() => setDeleting(null)}
          >
            Keep dataset
          </Button>
          <Button
            color="red"
            loading={remove.isPending}
            disabled={remove.isPending || showingPreviousResults}
            onClick={() => {
              if (deleting && !showingPreviousResults) {
                remove.mutate(deleting.id, {
                  onSuccess: () => setDeleting(null),
                });
              }
            }}
          >
            Delete dataset
          </Button>
        </div>
      </Modal>
    </div>
  );
}
