import { useEffect, useRef, useState } from "react";
import { Button, Checkbox, Group, Stack, TextInput } from "@mantine/core";
import { useDebouncedValue } from "@mantine/hooks";
import { useInfiniteQuery } from "@tanstack/react-query";
import { Search } from "lucide-react";

import { LibraryCheckboxFilter, LibraryFilters } from "../../components/library/LibraryFilters";
import { LibraryFilterChip } from "../../components/library/LibraryFilterChip";
import { ResourceName } from "../../components/library/ResourceName";
import { queryKeys } from "../../data/queryKeys";
import { useSession } from "../../session/SessionContext";
import { updatedLabels } from "../../components/library/libraryOptions";
import {
  dashboardContentLabels,
  emptyDashboardFilters,
  type DashboardFilters,
} from "./dashboardFilters";
import { useDashboardDatasetNames } from "./hooks";

function DatasetFilterSelect({
  value,
  onChange,
}: {
  value: string[];
  onChange: (value: string[]) => void;
}) {
  const { adapter, cacheScope } = useSession();
  const [search, setSearch] = useState("");
  const [debouncedSearch] = useDebouncedValue(search.trim(), 300);
  const searching = search.trim() !== debouncedSearch;
  const scroll = useRef<HTMLDivElement>(null);
  const nextPage = useRef<HTMLDivElement>(null);
  const datasets = useInfiniteQuery({
    queryKey: [
      ...queryKeys.datasets.list(cacheScope),
      "dashboard-filter-sources",
      debouncedSearch,
    ],
    queryFn: ({ pageParam }) =>
      adapter.listDatasets({
        page: pageParam,
        search: debouncedSearch,
        sort: "NameAscending",
      }),
    initialPageParam: 1,
    getNextPageParam: (last, _pages, requestedPage) =>
      last.page === requestedPage && last.page < last.totalPages
        ? last.page + 1
        : undefined,
    enabled: !searching,
  });
  const items = new Map(
    datasets.data?.pages.flatMap((page) =>
      page.items.map(({ id, name }) => [id, name] as const),
    ),
  );
  const names = useDashboardDatasetNames(value.filter((id) => !items.has(id)));
  const { fetchNextPage, hasNextPage, isFetching, isFetchNextPageError } =
    datasets;

  useEffect(() => {
    const target = nextPage.current;
    const root = scroll.current;
    if (
      !target ||
      !root ||
      searching ||
      !hasNextPage ||
      isFetching ||
      isFetchNextPageError
    )
      return;

    const observer = new IntersectionObserver(
      ([entry]) => {
        if (entry.isIntersecting) {
          observer.disconnect();
          void fetchNextPage();
        }
      },
      { root, rootMargin: "0px 0px 72px" },
    );
    observer.observe(target);
    return () => observer.disconnect();
  }, [fetchNextPage, hasNextPage, isFetching, isFetchNextPageError, searching]);

  function toggle(id: string) {
    onChange(
      value.includes(id) ? value.filter((item) => item !== id) : [...value, id],
    );
  }

  return (
    <section className="dashboard-source-filter" aria-label="Data sources">
      <TextInput
        label="Data sources"
        aria-label="Search data sources"
        placeholder="Search datasets…"
        leftSection={<Search size={16} aria-hidden="true" />}
        value={search}
        onChange={(event) => setSearch(event.currentTarget.value)}
      />
      {value.length > 0 && (
        <Group gap={4} role="group" aria-label="Selected data sources">
          {value.map((id) => (
            <LibraryFilterChip
              key={id}
              label={items.get(id) ?? names.get(id) ?? "Dataset"}
              onRemove={() => toggle(id)}
            />
          ))}
        </Group>
      )}
      {searching || datasets.isPending ? (
        <p className="muted" role="status">
          Searching datasets…
        </p>
      ) : datasets.isError && !datasets.data ? (
        <Group gap={8}>
          <span className="muted" role="alert">
            Could not load data sources.
          </span>
          <Button
            size="sm"
            variant="subtle"
            onClick={() => void datasets.refetch()}
          >
            Try again
          </Button>
        </Group>
      ) : !items.size ? (
        <p className="muted" role="status">
          No matching datasets.
        </p>
      ) : (
        <Stack
          ref={scroll}
          key={debouncedSearch}
          gap={8}
          className="dashboard-source-options"
          role="group"
          aria-label="Available data sources"
          tabIndex={0}
        >
          {[...items].map(([id, name]) => (
            <Checkbox
              key={id}
              className="dashboard-source-option"
              label={<ResourceName name={name} />}
              checked={value.includes(id)}
              onChange={() => toggle(id)}
            />
          ))}
          {datasets.isFetchingNextPage && (
            <span className="muted" role="status">
              Loading more datasets…
            </span>
          )}
          {isFetchNextPageError && (
            <Button
              size="sm"
              variant="subtle"
              onClick={() => void fetchNextPage()}
            >
              Retry loading more datasets
            </Button>
          )}
          {hasNextPage && (
            <div
              ref={nextPage}
              className="dashboard-source-sentinel"
              aria-hidden="true"
            />
          )}
        </Stack>
      )}
    </section>
  );
}

export function DashboardLibraryFilters({
  filters,
  onApply,
}: {
  filters: DashboardFilters;
  onApply: (value: DashboardFilters) => void;
}) {
  const [opened, setOpened] = useState(false);
  const [draft, setDraft] = useState(filters);

  return (
    <LibraryFilters
      label="Dashboard filters"
      opened={opened}
      onChange={setOpened}
      onOpen={() => setDraft(filters)}
      filtered={Object.values(filters).some((values) => values.length > 0)}
      onReset={() => setDraft(emptyDashboardFilters)}
      onApply={() => onApply(draft)}
    >
      <div className="dashboard-filter-content">
        <div className="dashboard-filter-groups">
          <LibraryCheckboxFilter
            label="Content"
            labels={dashboardContentLabels}
            value={draft.content}
            onChange={(content) => setDraft({ ...draft, content })}
          />
          <LibraryCheckboxFilter
            label="Last updated"
            labels={updatedLabels}
            value={draft.updated}
            onChange={(updated) => setDraft({ ...draft, updated })}
          />
        </div>
        {opened && (
          <DatasetFilterSelect
            value={draft.datasetIds}
            onChange={(datasetIds) => setDraft({ ...draft, datasetIds })}
          />
        )}
      </div>
    </LibraryFilters>
  );
}
