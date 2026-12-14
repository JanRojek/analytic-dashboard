import { ApiError } from "../data/api.ts";
import { normalizeDatasetName } from "../data/datasetName.ts";
import type {
  DashboardDataset,
  DataAdapter,
  Dataset,
  DatasetListItem,
  LastUpdatedRange,
  Widget,
} from "../data/types.ts";
import {
  normalizeDatasetListParams,
  normalizeDashboardListParams,
} from "../data/pagination.ts";
import { parseCsv } from "./csv.ts";
import { profileRows, queryRows } from "./analytics.ts";
import {
  mutateDemoState,
  normalizedName,
  readDemoState,
  requireDashboard,
  requireDataset,
} from "./store.ts";

const now = () => new Date().toISOString();
const id = () => crypto.randomUUID();

const thumbnails = new Map<
  string,
  { publicationId: string; visualRevision: number; image: Blob }
>();

function currentThumbnail(dashboard: { id: string; visualRevision?: number }) {
  const thumbnail = thumbnails.get(dashboard.id);
  if (thumbnail?.visualRevision === (dashboard.visualRevision ?? 0))
    return thumbnail;
  if (thumbnail) thumbnails.delete(dashboard.id);
  return undefined;
}

function matchesUpdated(
  value: string | null | undefined,
  ranges: readonly LastUpdatedRange[],
  referenceTime: number,
): boolean {
  if (!ranges.length) return true;
  if (!value) return false;

  const ageInDays = (referenceTime - Date.parse(value)) / 86_400_000;
  if (!Number.isFinite(ageInDays) || ageInDays < 0) return false;

  const range =
    ageInDays <= 7
      ? "Last7Days"
      : ageInDays <= 30
        ? "Days8To30"
        : "OlderThan30Days";

  return ranges.includes(range);
}

function dashboardName(value: string) {
  const name = value.replace(/^\p{White_Space}+|\p{White_Space}+$/gu, "");
  if (!name) throw new Error("Dashboard name cannot be empty.");
  if ([...name].length > 100)
    throw new Error("Dashboard name cannot be longer than 100 characters.");
  if (name.includes("\0"))
    throw new Error("Dashboard name cannot contain a null character.");
  return name;
}

function newDashboard(name: string) {
  const createdAtUtc = now();
  return {
    id: id(),
    name: dashboardName(name),
    revision: 0,
    createdAtUtc,
    lastUpdatedAtUtc: createdAtUtc,
  };
}

export const demoAdapter: DataAdapter = {
  async listDatasets(params) {
    const state = readDemoState();
    const normalized = normalizeDatasetListParams(params);
    const term = normalized.search.toLowerCase();
    const referenceTime = Date.now();
    const datasets = state.datasets
      .filter(
        ({ dataset, datasetType, lastUpdatedAtUtc }) =>
          (normalized.datasetType === "All" ||
            normalized.datasetType === (datasetType ?? "Original")) &&
          (!normalized.readyOnly || dataset.currentVersion !== null) &&
          (!normalized.statuses.length ||
            normalized.statuses.includes(
              dataset.currentVersion ? "Ready" : "Unknown",
            )) &&
          dataset.name.toLowerCase().includes(term) &&
          matchesUpdated(lastUpdatedAtUtc, normalized.updated, referenceTime),
      )
      .map(
        ({
          dataset,
          datasetType,
          columns,
          rows,
          lastUpdatedAtUtc,
        }): DatasetListItem => ({
          ...dataset,
          lastUpdatedAtUtc: lastUpdatedAtUtc ?? null,
          sourceFormat: !datasetType && dataset.currentVersion ? "CSV" : null,
          datasetType: datasetType ?? "Original",
          status: dataset.currentVersion ? "Ready" : "Unknown",
          latestImportStatus: null,
          qualityIssueCount: dataset.currentVersion
            ? columns.filter((column) =>
                rows.some((row) => row[column] === null),
              ).length
            : null,
        }),
      )
      .filter((dataset) => {
        if (!normalized.quality.length) return true;
        if (dataset.status !== "Ready") return false;

        const issueCount = dataset.qualityIssueCount;
        return normalized.quality.includes(
          issueCount === null
            ? "NotAssessed"
            : issueCount === 0
              ? "NoIssues"
              : "HasIssues",
        );
      })
      .sort((a, b) => {
        const tie = a.id.localeCompare(b.id);
        switch (normalized.sort) {
          case "Oldest":
            return a.createdAtUtc.localeCompare(b.createdAtUtc) || tie;
          case "NameAscending":
            return a.name.localeCompare(b.name) || tie;
          case "NameDescending":
            return b.name.localeCompare(a.name) || tie;
          case "MostRows":
          case "FewestRows": {
            const aRows = a.currentVersion?.rowCount;
            const bRows = b.currentVersion?.rowCount;
            if (aRows === undefined) return bRows === undefined ? tie : 1;
            if (bRows === undefined) return -1;

            return (
              (normalized.sort === "MostRows"
                ? bRows - aRows
                : aRows - bRows) || tie
            );
          }
          case "MostIssues":
            return (
              (b.qualityIssueCount ?? -1) - (a.qualityIssueCount ?? -1) || tie
            );
          case "LastUpdated":
            return (
              (b.lastUpdatedAtUtc ?? "").localeCompare(
                a.lastUpdatedAtUtc ?? "",
              ) || tie
            );
          case "Newest":
            return b.createdAtUtc.localeCompare(a.createdAtUtc) || tie;
        }
      });
    const totalCount = datasets.length;
    const totalPages = Math.max(1, Math.ceil(totalCount / normalized.pageSize));
    const page = normalized.page <= totalPages ? normalized.page : 1;
    const offset = (page - 1) * normalized.pageSize;

    return {
      items: datasets.slice(offset, offset + normalized.pageSize),
      page,
      pageSize: normalized.pageSize,
      totalCount,
      totalPages,
    };
  },
  async getDataset(d) {
    const { dataset, lastUpdatedAtUtc, sourceFileSizeBytes } = requireDataset(
      readDemoState(),
      d,
    );

    return {
      ...dataset,
      lastUpdatedAtUtc: lastUpdatedAtUtc ?? null,
      currentVersion: dataset.currentVersion
        ? {
            ...dataset.currentVersion,
            sourceFileSizeBytes: sourceFileSizeBytes ?? null,
            parquetFileSizeBytes: null,
          }
        : null,
    };
  },
  async renameDataset(d, name) {
    const { name: normalized, error } = normalizeDatasetName(name);
    if (error) throw new Error(error);

    mutateDemoState((state) => {
      const item = requireDataset(state, d);
      if (item.dataset.name === normalized) return;

      item.dataset.name = normalized;
      item.lastUpdatedAtUtc = now();
    });
  },
  async getDatasetUsage(d) {
    const state = readDemoState();
    requireDataset(state, d);
    const dashboardIds = new Set(
      state.widgets
        .filter((widget) => widget.datasetId === d)
        .map((widget) => widget.dashboardId),
    );
    return state.dashboards
      .filter((dashboard) => dashboardIds.has(dashboard.id))
      .sort((a, b) => a.name.localeCompare(b.name) || a.id.localeCompare(b.id))
      .map(({ id, name }) => ({ id, name }));
  },
  async getImportStatus(d) {
    requireDataset(readDemoState(), d);
    return null;
  },
  async getProfile(d) {
    const item = requireDataset(readDemoState(), d);
    return profileRows(item.dataset, item.columns, item.rows);
  },
  async getDatasetRows(d, page, pageSize) {
    const item = requireDataset(readDemoState(), d);

    if (pageSize < 1 || pageSize > 100) {
      throw new Error("Page size must be between 1 and 100.");
    }

    const normalizedPage = page <= 0 ? 1 : page;

    const totalRows = item.rows.length;
    const totalPages = Math.max(1, Math.ceil(totalRows / pageSize));

    const actualPage = Math.min(normalizedPage, totalPages);

    const offset = (actualPage - 1) * pageSize;

    return {
      items: item.rows.slice(offset, offset + pageSize),
      page: actualPage,
      pageSize,
      totalRows,
      totalPages,
    };
  },
  async importCsv(file) {
    if (!/\.csv$/i.test(file.name))
      throw new Error("Choose a .csv file to import.");
    if (file.size > 10 * 1024 * 1024)
      throw new Error("The local demo supports files up to 10 MB.");
    const { columns, rows } = parseCsv(await file.text());
    return mutateDemoState((state) => {
      const dataset: Dataset = {
        id: id(),
        name: normalizedName(file.name.replace(/\.csv$/i, ""), 200),
        createdAtUtc: now(),
        currentVersion: {
          id: id(),
          versionNumber: 1,
          originalFileName: file.name,
          rowCount: rows.length,
          columnCount: columns.length,
        },
      };
      state.datasets.unshift({
        dataset,
        columns,
        rows,
        lastUpdatedAtUtc: dataset.createdAtUtc,
        sourceFileSizeBytes: file.size,
      });
      return { datasetId: dataset.id };
    });
  },
  async deleteDataset(d) {
    mutateDemoState((state) => {
      requireDataset(state, d);
      const affectedDashboards = new Set<string>();

      for (const widget of state.widgets) {
        if (widget.datasetId !== d) continue;
        widget.datasetId = null;
        affectedDashboards.add(widget.dashboardId);
      }

      const updatedAt = now();
      for (const dashboard of state.dashboards) {
        if (!affectedDashboards.has(dashboard.id)) continue;
        dashboard.lastUpdatedAtUtc = updatedAt;
        dashboard.revision += 1;
        dashboard.visualRevision = (dashboard.visualRevision ?? 0) + 1;
      }

      state.datasets = state.datasets.filter((item) => item.dataset.id !== d);
      delete state.recipes[d];
    });
  },
  async query(d, config) {
    const item = requireDataset(readDemoState(), d);
    return queryRows(item.columns, item.rows, config);
  },
  async listDashboards(params) {
    const state = readDemoState();
    const normalized = normalizeDashboardListParams(params);
    const term = normalized.search.toLowerCase();
    const referenceTime = Date.now();
    const widgetsByDashboard = new Map<string, Widget[]>();
    for (const widget of state.widgets) {
      const widgets = widgetsByDashboard.get(widget.dashboardId);
      if (widgets) widgets.push(widget);
      else widgetsByDashboard.set(widget.dashboardId, [widget]);
    }

    const dashboards = state.dashboards
      .filter(({ id, name, lastUpdatedAtUtc }) => {
        if (
          !name.toLowerCase().includes(term) ||
          !matchesUpdated(lastUpdatedAtUtc, normalized.updated, referenceTime)
        ) {
          return false;
        }

        const widgets = widgetsByDashboard.get(id) ?? [];
        return (
          (!normalized.content.length ||
            normalized.content.includes(
              widgets.length ? "ContainsWidgets" : "Empty",
            )) &&
          (!normalized.datasetIds.length ||
            widgets.some(
              (widget) =>
                widget.datasetId !== null &&
                normalized.datasetIds.includes(widget.datasetId.toLowerCase()),
            ))
        );
      })
      .map((dashboard) => ({
        id: dashboard.id,
        name: dashboard.name,
        createdAtUtc: dashboard.createdAtUtc,
        lastUpdatedAtUtc: dashboard.lastUpdatedAtUtc ?? null,
        widgetCount: widgetsByDashboard.get(dashboard.id)?.length ?? 0,
        visualRevision: dashboard.visualRevision ?? 0,
        thumbnailPublicationId:
          currentThumbnail(dashboard)?.publicationId ?? null,
      }))
      .sort((a, b) => {
        const tie = a.id.localeCompare(b.id);
        switch (normalized.sort) {
          case "Newest":
            return b.createdAtUtc.localeCompare(a.createdAtUtc) || tie;
          case "Oldest":
            return a.createdAtUtc.localeCompare(b.createdAtUtc) || tie;
          case "NameAscending":
            return a.name.localeCompare(b.name) || tie;
          case "NameDescending":
            return b.name.localeCompare(a.name) || tie;
          case "MostWidgets":
            return b.widgetCount - a.widgetCount || tie;
          case "FewestWidgets":
            return a.widgetCount - b.widgetCount || tie;
          case "LastUpdated":
            return (
              (b.lastUpdatedAtUtc ?? "").localeCompare(
                a.lastUpdatedAtUtc ?? "",
              ) || tie
            );
        }
      });
    const totalCount = dashboards.length;
    const totalPages = Math.max(1, Math.ceil(totalCount / normalized.pageSize));
    const page = normalized.page <= totalPages ? normalized.page : 1;
    const offset = (page - 1) * normalized.pageSize;
    const items = dashboards.slice(offset, offset + normalized.pageSize);
    return {
      items,
      page,
      pageSize: normalized.pageSize,
      totalCount,
      totalPages,
    };
  },
  async getDashboard(d) {
    const state = readDemoState();
    const dashboard = requireDashboard(state, d);
    const widgets = state.widgets.filter((widget) => widget.dashboardId === d);
    const sources = new Set(widgets.map((widget) => widget.datasetId));

    return {
      ...dashboard,
      lastUpdatedAtUtc: dashboard.lastUpdatedAtUtc ?? null,
      widgetCount: widgets.length,
      datasets: state.datasets
        .filter(({ dataset }) => sources.has(dataset.id))
        .map(({ dataset, datasetType }): DashboardDataset => ({
          id: dataset.id,
          name: dataset.name,
          datasetType: datasetType ?? "Original",
          sourceFormat: !datasetType && dataset.currentVersion ? "CSV" : null,
        }))
        .sort(
          (a, b) => a.name.localeCompare(b.name) || a.id.localeCompare(b.id),
        ),
    };
  },
  async getDashboardEditorState(d) {
    const state = readDemoState();
    const dashboard = requireDashboard(state, d);

    return {
      dashboard: {
        id: dashboard.id,
        name: dashboard.name,
        revision: dashboard.revision,
        visualRevision: dashboard.visualRevision ?? 0,
        thumbnailPublicationId:
          currentThumbnail(dashboard)?.publicationId ?? null,
      },
      widgets: state.widgets
        .filter((widget) => widget.dashboardId === d)
        .map((widget) => ({
          ...widget,
          layout: { ...widget.layout },
        })),
    };
  },
  async getDashboardThumbnail(d, publicationId, options) {
    options?.signal?.throwIfAborted();
    const dashboard = readDemoState().dashboards.find(({ id }) => id === d);
    const thumbnail = dashboard && currentThumbnail(dashboard);
    if (
      !thumbnail ||
      (publicationId && thumbnail.publicationId !== publicationId)
    ) {
      throw new ApiError("Dashboard thumbnail not found.", 404);
    }
    return thumbnail.image;
  },
  async publishDashboardThumbnail(d, image, condition) {
    if (image.size > 512 * 1024)
      throw new ApiError("Thumbnail exceeds 512 KiB.", 413);
    if (image.type !== "image/webp")
      throw new ApiError("Expected image/webp.", 415);

    const state = readDemoState();
    const dashboard = state.dashboards.find(({ id }) => id === d);
    if (!dashboard) throw new ApiError("Dashboard thumbnail not found.", 404);
    const visualRevision = dashboard.visualRevision ?? 0;
    const previous = currentThumbnail(dashboard)?.publicationId ?? null;
    if (
      visualRevision !== condition.visualRevision ||
      previous !== condition.previousPublicationId ||
      !state.widgets.some(({ dashboardId }) => dashboardId === d)
    ) {
      throw new ApiError(
        "The dashboard or thumbnail publication changed, or the dashboard is empty.",
        409,
      );
    }

    const publicationId = id();
    thumbnails.set(d, { publicationId, visualRevision, image });
    return { publicationId };
  },
  async createDashboard(name) {
    return mutateDemoState((state) => {
      const dashboard = newDashboard(name);
      state.dashboards.unshift(dashboard);
      return { ...dashboard, widgetCount: 0, datasets: [] };
    });
  },
  async renameDashboard(d, name) {
    mutateDemoState((state) => {
      const dashboard = requireDashboard(state, d);
      const normalized = dashboardName(name);
      if (normalized !== dashboard.name) {
        dashboard.name = normalized;
        dashboard.lastUpdatedAtUtc = now();
      }
    });
  },
  async duplicateDashboard(d, name) {
    return mutateDemoState((state) => {
      requireDashboard(state, d);
      const copy = newDashboard(name);
      const widgets = state.widgets.filter(
        (widget) => widget.dashboardId === d,
      );
      const ownedDatasets = new Set(
        state.datasets.map(({ dataset }) => dataset.id),
      );
      if (
        widgets.some(
          ({ datasetId }) =>
            datasetId !== null && !ownedDatasets.has(datasetId),
        )
      ) {
        throw new Error("This dashboard was not found.");
      }

      state.dashboards.unshift(copy);
      state.widgets.push(
        ...widgets.map((widget) => ({
          ...widget,
          id: id(),
          dashboardId: copy.id,
          layout: { ...widget.layout },
          createdAtUtc: copy.createdAtUtc,
        })),
      );

      return { id: copy.id };
    });
  },
  async deleteDashboard(d) {
    mutateDemoState((state) => {
      requireDashboard(state, d);
      state.dashboards = state.dashboards.filter((item) => item.id !== d);
      state.widgets = state.widgets.filter((item) => item.dashboardId !== d);
    });
    thumbnails.delete(d);
  },
  async listWidgets(d) {
    const state = readDemoState();
    requireDashboard(state, d);
    return state.widgets.filter((item) => item.dashboardId === d);
  },
  async widgetData(d, w) {
    const state = readDemoState();
    requireDashboard(state, d);
    const widget = state.widgets.find(
      (item) => item.dashboardId === d && item.id === w,
    );
    if (!widget) throw new Error("This chart was not found.");
    if (widget.datasetId === null) {
      throw new Error("The chart source dataset is unavailable.");
    }
    const data = requireDataset(state, widget.datasetId);
    return queryRows(data.columns, data.rows, widget);
  },

  async updateDashboardWidgets(d, updates, expectedRevision) {
    return mutateDemoState((state) => {
      const dashboard = requireDashboard(state, d);

      if (dashboard.revision !== expectedRevision) {
        throw new Error("Dashboard revision conflict.");
      }

      const widgets = state.widgets.filter(
        (widget) => widget.dashboardId === d,
      );

      const existingWidgetsById = new Map(
        widgets.map((widget) => [widget.id, widget]),
      );

      const submittedIds = new Set(updates.map((update) => update.widgetId));

      if (
        submittedIds.size !== updates.length ||
        updates.some(
          (update) =>
            !update.widgetId ||
            update.widgetId === "00000000-0000-0000-0000-000000000000",
        )
      ) {
        throw new Error("Widget IDs must be non-empty and unique.");
      }

      const validated = updates.map((update) => {
        const title = normalizedName(update.title, 200);
        const groupByColumn = update.groupByColumn.trim();
        const measureColumn = update.measureColumn.trim();

        if (
          !groupByColumn ||
          !measureColumn ||
          [...groupByColumn].length > 255 ||
          [...measureColumn].length > 255
        ) {
          throw new Error("Invalid widget column configuration.");
        }

        if (
          !["Kpi", "BarChart", "LineChart", "PieChart"].includes(update.type)
        ) {
          throw new Error("Unsupported widget type.");
        }

        const { x, y, width, height } = update.layout;

        if (
          ![x, y, width, height].every(Number.isInteger) ||
          x < 0 ||
          y < 0 ||
          width < 6 ||
          height < 14 ||
          x + width > 24
        ) {
          throw new Error("Invalid widget layout.");
        }

        const existing = existingWidgetsById.get(update.widgetId);

        if (update.datasetId === null) {
          // Only an already detached widget may be saved without a source.
          if (!existing || existing.datasetId !== null) {
            throw new Error("A new or connected widget needs a dataset.");
          }
        } else {
          if (existing?.datasetId === null) {
            throw new Error("Reconnecting a detached widget is not supported.");
          }
          const dataset = requireDataset(state, update.datasetId);

          queryRows(dataset.columns, dataset.rows, {
            groupByColumn,
            measureColumn,
            aggregation: update.aggregation,
          });
        }

        return {
          ...update,
          title,
          groupByColumn,
          measureColumn,
        };
      });

      for (let i = 0; i < validated.length; i++) {
        for (let j = i + 1; j < validated.length; j++) {
          const a = validated[i].layout;
          const b = validated[j].layout;

          const intersects =
            a.x < b.x + b.width &&
            b.x < a.x + a.width &&
            a.y < b.y + b.height &&
            b.y < a.y + a.height;

          if (intersects) {
            throw new Error("Widget layouts must not overlap.");
          }
        }
      }

      const synchronizedWidgets: Widget[] = validated.map((update) => {
        const existing = existingWidgetsById.get(update.widgetId);

        return {
          id: update.widgetId,
          dashboardId: d,
          datasetId: update.datasetId,
          type: update.type,
          title: update.title,
          groupByColumn: update.groupByColumn,
          measureColumn: update.measureColumn,
          aggregation: update.aggregation,
          layout: { ...update.layout },
          createdAtUtc: existing?.createdAtUtc ?? now(),
        };
      });

      const changed =
        synchronizedWidgets.length !== widgets.length ||
        synchronizedWidgets.some((widget) => {
          const previous = existingWidgetsById.get(widget.id);
          return (
            !previous ||
            previous.datasetId !== widget.datasetId ||
            previous.type !== widget.type ||
            previous.title !== widget.title ||
            previous.groupByColumn !== widget.groupByColumn ||
            previous.measureColumn !== widget.measureColumn ||
            previous.aggregation !== widget.aggregation ||
            previous.layout.x !== widget.layout.x ||
            previous.layout.y !== widget.layout.y ||
            previous.layout.width !== widget.layout.width ||
            previous.layout.height !== widget.layout.height
          );
        });

      if (changed) {
        dashboard.lastUpdatedAtUtc = now();
        dashboard.visualRevision = (dashboard.visualRevision ?? 0) + 1;
      }

      state.widgets = [
        ...state.widgets.filter((widget) => widget.dashboardId !== d),
        ...synchronizedWidgets,
      ];

      dashboard.revision += 1;

      return {
        revision: dashboard.revision,
        visualRevision: dashboard.visualRevision ?? 0,
        thumbnailPublicationId: changed
          ? null
          : (currentThumbnail(dashboard)?.publicationId ?? null),
      };
    });
  },
};
