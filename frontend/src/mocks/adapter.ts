import { normalizeDatasetName } from "../data/datasetName.ts";
import type {
  DataAdapter,
  Dataset,
  DatasetListItem,
  Widget,
} from "../data/types.ts";
import {
  normalizeDatasetListParams,
  normalizePagination,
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

export const demoAdapter: DataAdapter = {
  async listDatasets(params) {
    const state = readDemoState();
    const normalized = normalizeDatasetListParams(params);
    const term = normalized.search.toLowerCase();
    const datasets = state.datasets
      .filter(
        ({ dataset, datasetType }) =>
          (normalized.datasetType === "All" ||
            normalized.datasetType === (datasetType ?? "Original")) &&
          (!normalized.readyOnly || dataset.currentVersion !== null) &&
          (!normalized.statuses.length ||
            normalized.statuses.includes(
              dataset.currentVersion ? "Ready" : "Unknown",
            )) &&
          dataset.name.toLowerCase().includes(term),
      )
      .map(({ dataset, datasetType, columns, rows }): DatasetListItem => ({
        ...dataset,
        sourceFormat: "CSV",
        datasetType: datasetType ?? "Original",
        status: dataset.currentVersion ? "Ready" : "Unknown",
        latestImportStatus: null,
        qualityIssueCount: dataset.currentVersion
          ? columns.filter((column) => rows.some((row) => row[column] === null))
              .length
          : null,
      }))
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
  async getDatasetsSummary() {
    const state = readDemoState();
    const datasets = state.datasets;
    const ready = datasets.filter(
      (item) => item.dataset.currentVersion !== null,
    );
    return {
      totalCount: datasets.length,
      readyCount: ready.length,
      totalRows: ready.reduce(
        (sum, item) => sum + item.dataset.currentVersion!.rowCount,
        0,
      ),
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

      for (const dashboard of state.dashboards) {
        if (affectedDashboards.has(dashboard.id)) dashboard.revision += 1;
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
    const dashboards = state.dashboards.sort(
      (a, b) =>
        b.createdAtUtc.localeCompare(a.createdAtUtc) ||
        a.id.localeCompare(b.id),
    );
    const normalized = normalizePagination(params);
    const totalCount = dashboards.length;
    const totalPages = Math.max(1, Math.ceil(totalCount / normalized.pageSize));
    const page = normalized.page <= totalPages ? normalized.page : 1;
    const offset = (page - 1) * normalized.pageSize;
    const items = dashboards
      .slice(offset, offset + normalized.pageSize)
      .map(({ id, name, createdAtUtc }) => ({
        id,
        name,
        createdAtUtc,
      }));
    return {
      items,
      page,
      pageSize: normalized.pageSize,
      totalCount,
      totalPages,
    };
  },
  async getDashboard(d) {
    return requireDashboard(readDemoState(), d);
  },
  async getDashboardEditorState(d) {
    const state = readDemoState();
    const dashboard = requireDashboard(state, d);

    return {
      dashboard: {
        id: dashboard.id,
        name: dashboard.name,
        revision: dashboard.revision,
      },
      widgets: state.widgets
        .filter((widget) => widget.dashboardId === d)
        .map((widget) => ({
          ...widget,
          layout: { ...widget.layout },
        })),
    };
  },
  async createDashboard(name) {
    return mutateDemoState((state) => {
      const dashboard = {
        id: id(),
        name: normalizedName(name),
        revision: 0,
        createdAtUtc: now(),
      };
      state.dashboards.unshift(dashboard);
      return dashboard;
    });
  },
  async deleteDashboard(d) {
    mutateDemoState((state) => {
      requireDashboard(state, d);
      state.dashboards = state.dashboards.filter((item) => item.id !== d);
      state.widgets = state.widgets.filter((item) => item.dashboardId !== d);
    });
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

      state.widgets = [
        ...state.widgets.filter((widget) => widget.dashboardId !== d),
        ...synchronizedWidgets,
      ];

      dashboard.revision += 1;

      return { revision: dashboard.revision };
    });
  },
};
