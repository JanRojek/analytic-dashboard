import { useEffect, useRef, useState } from "react";
import { Button, Group, Select, Skeleton, TextInput } from "@mantine/core";
import { useDebouncedValue } from "@mantine/hooks";
import { notificationsStore } from "@mantine/notifications";
import { CircleX, LayoutDashboard, Plus, Search } from "lucide-react";
import { useNavigate, useSearchParams } from "react-router-dom";

import { ResourceState } from "../../../components/feedback/ResourceState";
import { showToast } from "../../../components/feedback/showToast";
import { LibraryFilterChip } from "../../../components/library/LibraryFilterChip";
import { updatedLabels } from "../../../components/library/libraryOptions";
import { LibraryLoading } from "../../../components/library/LibraryLoading";
import { LibraryPagination } from "../../../components/library/LibraryPagination";
import {
  COLLECTION_PAGE_SIZES,
  DEFAULT_PAGE_SIZE,
  normalizePagination,
} from "../../../data/pagination";
import type {
  DashboardContentFilter,
  DashboardListItem,
  DashboardSort,
  LastUpdatedRange,
} from "../../../data/types";
import { editorScope, removeEditor } from "../../../mocks/editor";
import { useSession } from "../../../session/SessionContext";
import { DashboardDetailsDialog } from "../../dashboards/DashboardDetailsDialog";
import { DashboardNameDialog } from "../../dashboards/DashboardNameDialog";
import { DeleteDashboardDialog } from "../../dashboards/DeleteDashboardDialog";
import { DashboardLibraryFilters } from "../../dashboards/DashboardLibraryFilters";
import {
  dashboardContentLabels,
  emptyDashboardFilters,
  type DashboardFilters,
} from "../../dashboards/dashboardFilters";
import {
  useCreateDashboard,
  useDashboardDatasetNames,
  useDashboards,
  useDeleteDashboard,
  useDuplicateDashboard,
  useRenameDashboard,
} from "../../dashboards/hooks";
import {
  DashboardCard,
  type DashboardAction,
} from "../components/DashboardCard";

const sortLabels = {
  LastUpdated: "Last updated",
  Newest: "Newest first",
  Oldest: "Oldest first",
  NameAscending: "Name A–Z",
  NameDescending: "Name Z–A",
  MostWidgets: "Most widgets",
  FewestWidgets: "Fewest widgets",
} satisfies Record<DashboardSort, string>;

const uuid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;

export function DashboardsPage() {
  const { cacheScope } = useSession();
  return <DashboardLibrary key={cacheScope} />;
}

function DashboardLibrary() {
  const { mode, session } = useSession();
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const [dialog, setDialog] = useState<
    | { action: "create" }
    | { action: DashboardAction; dashboard: DashboardListItem }
    | null
  >(null);
  const createButton = useRef<HTMLButtonElement>(null);
  const dialogTrigger = useRef<HTMLButtonElement | null>(null);
  const focusAfterClose = useRef(false);

  const search = params.get("search") ?? "";
  const sortParam = params.get("sort") ?? "";
  const sort = Object.hasOwn(sortLabels, sortParam)
    ? (sortParam as DashboardSort)
    : "LastUpdated";
  const pagination = normalizePagination({
    page: Number(params.get("page") ?? 1),
    pageSize: Number(params.get("pageSize") ?? DEFAULT_PAGE_SIZE),
  });
  const filters: DashboardFilters = {
    content: [...new Set(params.getAll("content"))].filter(
      (value): value is DashboardContentFilter =>
        Object.hasOwn(dashboardContentLabels, value),
    ),
    datasetIds: [...new Set(params.getAll("datasetId"))].filter((id) =>
      mode === "demo"
        ? Boolean(id)
        : uuid.test(id) && id !== "00000000-0000-0000-0000-000000000000",
    ),
    updated: [...new Set(params.getAll("updated"))].filter(
      (value): value is LastUpdatedRange => Object.hasOwn(updatedLabels, value),
    ),
  };
  const names = useDashboardDatasetNames(filters.datasetIds);
  const hasFilters = Object.values(filters).some((values) => values.length > 0);
  const filtered = Boolean(search.trim() || hasFilters);
  const [debouncedSearch] = useDebouncedValue(search, 300);
  const searching = search.trim() !== debouncedSearch.trim();
  const dashboards = useDashboards(
    { ...pagination, search: debouncedSearch, sort, ...filters },
    !searching,
    true,
  );
  const result = dashboards.data;
  const previous =
    Boolean(result) && (searching || dashboards.isPlaceholderData);
  const updating = searching || dashboards.isFetching;

  const create = useCreateDashboard();
  const rename = useRenameDashboard();
  const duplicate = useDuplicateDashboard();
  const remove = useDeleteDashboard();

  useEffect(() => {
    if (!result || previous || updating || dashboards.isError) return;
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
  }, [dashboards.isError, params, previous, result, setParams, updating]);

  useEffect(() => {
    if (dialog || !focusAfterClose.current) return;
    focusAfterClose.current = false;
    const trigger = dialogTrigger.current;
    if (trigger?.isConnected && !trigger.disabled)
      trigger.focus({ preventScroll: true });
    else createButton.current?.focus({ preventScroll: true });
  }, [dialog]);

  function changeOption(key: string, value: string, replace = false) {
    setParams(
      (current) => {
        const next = new URLSearchParams(current);
        if (value) next.set(key, value);
        else next.delete(key);
        if (key !== "page") next.set("page", "1");
        return next;
      },
      { replace },
    );
  }

  function applyFilters(value: DashboardFilters, clearSearch = false) {
    setParams((current) => {
      const next = new URLSearchParams(current);
      for (const [key, values] of [
        ["content", value.content],
        ["datasetId", value.datasetIds],
        ["updated", value.updated],
      ] as const) {
        next.delete(key);
        for (const item of values) next.append(key, item);
      }
      if (clearSearch) next.delete("search");
      next.set("page", "1");
      return next;
    });
  }

  function closeDialog() {
    focusAfterClose.current = true;
    setDialog(null);
  }

  function openCreate() {
    dialogTrigger.current = createButton.current;
    setDialog({ action: "create" });
  }

  function selectAction(
    action: DashboardAction,
    dashboard: DashboardListItem,
    trigger: HTMLButtonElement,
  ) {
    if (previous) return;
    dialogTrigger.current = trigger;
    setDialog({ action, dashboard });
  }

  async function saveName(name: string) {
    if (!dialog) return;
    try {
      if (dialog.action === "create") {
        const created = await create.mutateAsync(name);
        showToast(notificationsStore, {
          tone: "success",
          title: "Dashboard created",
        });
        navigate(`/dashboards/${encodeURIComponent(created.id)}/edit`);
      } else if (dialog.action === "rename") {
        await rename.mutateAsync({ dashboardId: dialog.dashboard.id, name });
        closeDialog();
        showToast(notificationsStore, {
          tone: "success",
          title: "Dashboard renamed",
        });
      } else if (dialog.action === "duplicate") {
        await duplicate.mutateAsync({ dashboardId: dialog.dashboard.id, name });
        closeDialog();
        showToast(notificationsStore, {
          tone: "success",
          title: "Dashboard duplicated",
        });
      }
    } catch (error) {
      const title =
        dialog.action === "create"
          ? "Could not create dashboard"
          : dialog.action === "rename"
            ? "Could not rename dashboard"
            : "Could not duplicate dashboard";
      showToast(notificationsStore, { tone: "error", title });
      throw error;
    }
  }

  async function deleteDashboard(dashboardId: string) {
    try {
      await remove.mutateAsync(dashboardId);
    } catch (error) {
      showToast(notificationsStore, {
        tone: "error",
        title: "Could not delete dashboard",
      });
      throw error;
    }
    try {
      removeEditor(editorScope(mode, session?.user.id ?? ""), dashboardId);
    } catch {
      // The server deletion remains successful if local storage is unavailable.
    }
    closeDialog();
    showToast(notificationsStore, {
      tone: "success",
      title: "Dashboard deleted",
    });
  }

  const pageSizes = [
    ...new Set([...COLLECTION_PAGE_SIZES, pagination.pageSize]),
  ]
    .sort((a, b) => a - b)
    .map((size) => ({ value: String(size), label: `${size} per page` }));

  return (
    <div className="page-content aperture-library-page dashboard-library">
      <header className="aperture-library-heading aperture-library-title">
        <h1>
          <LayoutDashboard size={28} strokeWidth={1.75} aria-hidden="true" />{" "}
          Dashboards
        </h1>
        <Button
          ref={createButton}
          leftSection={<Plus size={18} aria-hidden="true" />}
          onClick={openCreate}
        >
          Create dashboard
        </Button>
      </header>

      <div className="aperture-library-toolbar">
        <TextInput
          placeholder="Search dashboards..."
          aria-label="Search dashboards"
          value={search}
          leftSection={<Search size={16} aria-hidden="true" />}
          onChange={(event) =>
            changeOption("search", event.currentTarget.value, true)
          }
        />
        <Group gap={8} className="dashboard-toolbar-actions">
          <DashboardLibraryFilters filters={filters} onApply={applyFilters} />
          <Select
            aria-label="Sort dashboards"
            className="dashboard-library-sort"
            value={sort}
            data={Object.entries(sortLabels).map(([value, label]) => ({
              value,
              label,
            }))}
            allowDeselect={false}
            onChange={(value) =>
              value &&
              changeOption("sort", value === "LastUpdated" ? "" : value)
            }
          />
          <Select
            aria-label="Dashboards per page"
            className="dashboard-library-page-size"
            value={String(pagination.pageSize)}
            data={pageSizes}
            allowDeselect={false}
            onChange={(value) => value && changeOption("pageSize", value)}
          />
        </Group>
      </div>

      {hasFilters && (
        <Group gap={8} role="group" aria-label="Active filters">
          {filters.content.map((value) => (
            <LibraryFilterChip
              key={value}
              label={dashboardContentLabels[value]}
              onRemove={() =>
                applyFilters({
                  ...filters,
                  content: filters.content.filter((item) => item !== value),
                })
              }
            />
          ))}
          {filters.datasetIds.map((id) => (
            <LibraryFilterChip
              key={id}
              label={names.get(id) ?? "Dataset"}
              onRemove={() =>
                applyFilters({
                  ...filters,
                  datasetIds: filters.datasetIds.filter((item) => item !== id),
                })
              }
            />
          ))}
          {filters.updated.map((value) => (
            <LibraryFilterChip
              key={value}
              label={updatedLabels[value]}
              onRemove={() =>
                applyFilters({
                  ...filters,
                  updated: filters.updated.filter((item) => item !== value),
                })
              }
            />
          ))}
          <Button
            size="sm"
            variant="subtle"
            onClick={() => applyFilters(emptyDashboardFilters)}
          >
            Clear all
          </Button>
        </Group>
      )}

      <div className="aperture-library-results">
        {updating && (
          <LibraryLoading previous={previous} resource="dashboards" />
        )}
        {!result && (searching || dashboards.isPending) ? (
          <div
            className="dashboard-card-grid"
            role="status"
            aria-label="Loading dashboards"
          >
            {[0, 1, 2].map((item) => (
              <div className="dashboard-card" key={item} aria-hidden="true">
                <Skeleton className="dashboard-thumbnail" />
                <div className="dashboard-card-info">
                  <Skeleton height={15} width="56%" />
                  <Skeleton height={12} width="68%" />
                </div>
              </div>
            ))}
          </div>
        ) : dashboards.isLoadingError && !searching ? (
          <ResourceState
            Icon={CircleX}
            tone="error"
            title="Could not load dashboards"
            description="Try again to load your dashboards."
            action={
              <Button
                variant="outline"
                onClick={() => void dashboards.refetch()}
              >
                Try again
              </Button>
            }
          />
        ) : previous && !result?.totalCount ? null : !result?.totalCount &&
          filtered ? (
          <ResourceState
            Icon={Search}
            title="No matching dashboards"
            description="Try a different search term or adjust your filters."
            action={
              <Button
                variant="outline"
                onClick={() => applyFilters(emptyDashboardFilters, true)}
              >
                Clear filters
              </Button>
            }
          />
        ) : !result?.totalCount ? (
          <ResourceState
            Icon={LayoutDashboard}
            title="No dashboards yet"
            description="Create a dashboard to start adding charts."
            action={<Button onClick={openCreate}>Create dashboard</Button>}
          />
        ) : (
          <>
            <div className="dashboard-card-grid">
              {result.items.map((dashboard) => (
                <DashboardCard
                  key={dashboard.id}
                  dashboard={dashboard}
                  disabled={previous}
                  onAction={selectAction}
                />
              ))}
            </div>
            <LibraryPagination
              result={result}
              previous={previous}
              resource="dashboards"
              label="Dashboard pagination"
              onChange={(page) => changeOption("page", String(page))}
            />
          </>
        )}
      </div>

      {dialog?.action === "create" && (
        <DashboardNameDialog
          action="create"
          onClose={closeDialog}
          onSave={saveName}
        />
      )}
      {(dialog?.action === "rename" || dialog?.action === "duplicate") && (
        <DashboardNameDialog
          action={dialog.action}
          currentName={dialog.dashboard.name}
          onClose={closeDialog}
          onSave={saveName}
        />
      )}
      {dialog?.action === "details" && (
        <DashboardDetailsDialog
          dashboard={dialog.dashboard}
          onClose={closeDialog}
        />
      )}
      {dialog?.action === "delete" && (
        <DeleteDashboardDialog
          dashboard={dialog.dashboard}
          onClose={closeDialog}
          onDelete={() => deleteDashboard(dialog.dashboard.id)}
        />
      )}
    </div>
  );
}
