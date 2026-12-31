import {
  delimitedFormat,
  type ImportSessions,
  type ImportDiagnostics,
  type ValueDiagnostics,
  type PreviewAlternative,
} from "./importSessions.ts";
import type {
  DashboardDetails,
  DashboardListItem,
  DashboardEditorState,
  DataAdapter,
  DatasetDetails,
  DatasetListItem,
  DatasetUsageDashboard,
  DatasetProfile,
  DatasetRowsPage,
  PagedResult,
  QueryItem,
  User,
  Widget,
  ImportStatus,
  UpdateDashboardWidgetsResponse,
} from "./types";

import {
  normalizeDatasetListParams,
  normalizeDashboardListParams,
} from "./pagination.ts";

const sessionExpiryListeners = new Set<() => void>();

export function subscribeToSessionExpiry(listener: () => void): () => void {
  sessionExpiryListeners.add(listener);
  return () => {
    sessionExpiryListeners.delete(listener);
  };
}

function reportSessionExpiry(path: string): void {
  if (
    !/^\/(?:datasets|dashboards)(?:\/|\?|$)/.test(path) &&
    path !== "/auth/me" &&
    path !== "/auth/logout"
  )
    return;
  for (const listener of sessionExpiryListeners) {
    try {
      listener();
    } catch {
      /* A subscriber must not replace the API error returned to the caller. */
    }
  }
}

export class ApiError extends Error {
  readonly status: number;
  readonly code?: string;
  readonly expectedRevision?: number;
  readonly currentRevision?: number;
  readonly workbookDiagnostics?: import("./xlsxImport").Diagnostics;
  readonly diagnostics?: ImportDiagnostics;
  readonly valueDiagnostics?: ValueDiagnostics;
  alternatives?: PreviewAlternative[];

  constructor(
    message: string,
    status: number,
    details: {
      workbookDiagnostics?: import("./xlsxImport").Diagnostics;
      code?: string;
      expectedRevision?: number;
      currentRevision?: number;
      diagnostics?: ImportDiagnostics;
      valueDiagnostics?: ValueDiagnostics;
      alternatives?: PreviewAlternative[];
    } = {},
  ) {
    super(message);
    this.name = "ApiError";
    this.status = status;
    this.workbookDiagnostics = details.workbookDiagnostics;
    this.code = details.code;
    this.expectedRevision = details.expectedRevision;
    this.currentRevision = details.currentRevision;
    this.diagnostics = details.diagnostics;
    this.valueDiagnostics = details.valueDiagnostics;
    this.alternatives = details.alternatives;
  }
}

async function request<T>(
  path: string,
  options: RequestInit = {},
  sessionSignal?: AbortSignal,
  parseBody?: (response: Response) => Promise<T>,
  timeoutMs = 30_000,
): Promise<T> {
  sessionSignal?.throwIfAborted();
  options.signal?.throwIfAborted();
  const signal = AbortSignal.any([
    AbortSignal.timeout(timeoutMs),
    ...(sessionSignal ? [sessionSignal] : []),
    ...(options.signal ? [options.signal] : []),
  ]);
  let response: Response;
  try {
    response = await fetch(`/api${path}`, {
      ...options,
      credentials: "include",
      signal,
      headers: {
        ...(options.body instanceof FormData
          ? {}
          : { "Content-Type": "application/json" }),
        ...options.headers,
      },
    });
  } catch (error) {
    sessionSignal?.throwIfAborted();
    options.signal?.throwIfAborted();
    if (error instanceof Error && error.name === "TimeoutError")
      throw new ApiError(
        "The server took too long to respond. Please try again.",
        0,
      );
    throw new ApiError(
      "Cannot reach the server. Check that the backend is running, then try again.",
      0,
    );
  }
  sessionSignal?.throwIfAborted();
  options.signal?.throwIfAborted();
  if (!response.ok) {
    const problem = (await response.json().catch(() => null)) as {
      detail?: string;
      title?: string;
      errors?: Record<string, string[]>;
      code?: unknown;
      expectedRevision?: unknown;
      currentRevision?: unknown;
      diagnostics?: ImportDiagnostics;
      valueDiagnostics?: ValueDiagnostics;
      alternatives?: PreviewAlternative[];
    } | null;
    sessionSignal?.throwIfAborted();
    options.signal?.throwIfAborted();
    if (response.status === 401) reportSessionExpiry(path);
    const validation = problem?.errors
      ? Object.values(problem.errors).flat().join(" ")
      : "";
    const fallback =
      response.status === 401
        ? "Your session has expired. Please sign in again."
        : response.status === 404
          ? "This item was not found or is no longer available."
          : response.status >= 500
            ? "The server could not complete this request. Please try again."
            : "The request could not be completed.";
    const message = validation || problem?.detail || problem?.title || fallback;
    const issues = problem?.diagnostics?.issues;
    const issue =
      issues?.length === 1 && issues[0].recordNumber != null ? issues[0] : null;
    throw new ApiError(
      issue
        ? `${message} Record ${issue.recordNumber} (${issue.kind}).`
        : message,
      response.status,
      {
        workbookDiagnostics: path.endsWith("/xlsx/validate")
          ? (problem?.diagnostics as unknown as import("./xlsxImport").Diagnostics)
          : undefined,
        diagnostics: path.endsWith("/xlsx/validate")
          ? undefined
          : problem?.diagnostics,
        valueDiagnostics: problem?.valueDiagnostics,
        alternatives: problem?.alternatives,
        code: typeof problem?.code === "string" ? problem.code : undefined,
        expectedRevision:
          typeof problem?.expectedRevision === "number"
            ? problem.expectedRevision
            : undefined,
        currentRevision:
          typeof problem?.currentRevision === "number"
            ? problem.currentRevision
            : undefined,
      },
    );
  }
  if (response.status === 204) return undefined as T;

  const result = parseBody
    ? await parseBody(response)
    : ((await response.json()) as T);
  sessionSignal?.throwIfAborted();
  options.signal?.throwIfAborted();
  return result;
}

const json = (body: unknown, method = "POST"): RequestInit => ({
  method,
  body: JSON.stringify(body),
});
const datasetPath = (id: string) => "/datasets/" + encodeURIComponent(id);
const dashboardPath = (id: string) => "/dashboards/" + encodeURIComponent(id);
const widgetsPath = (dashboardId: string, widgetId?: string) =>
  dashboardPath(dashboardId) +
  "/widgets" +
  (widgetId ? "/" + encodeURIComponent(widgetId) : "");

export const authApi = {
  login: (email: string, password: string, rememberMe: boolean) =>
    request<void>("/auth/login", json({ email, password, rememberMe })),
  me: (signal?: AbortSignal) => request<User>("/auth/me", {}, signal),
  register: (displayName: string, email: string, password: string) =>
    request<User>("/auth/register", json({ displayName, email, password })),
  logout: (signal?: AbortSignal) =>
    request<void>("/auth/logout", { method: "POST" }, signal),
  confirmEmail: (userId: string, token: string) =>
    request<void>("/auth/confirm-email", json({ userId, token })),
  registrationStatus: () =>
    request<{ status: "Pending" | "Confirmed" }>("/auth/registration-status"),
  completeRegistration: () =>
    request<void>("/auth/complete-registration", { method: "POST" }),
  resendConfirmation: (email: string) =>
    request<void>("/auth/resend-confirmation", json({ email })),
  forgotPassword: (email: string) =>
    request<void>("/auth/forgot-password", json({ email })),
  resetPassword: (userId: string, token: string, newPassword: string) =>
    request<void>("/auth/reset-password", json({ userId, token, newPassword })),
};

// Flat HTTP response: widget dashboardId is supplied by the enclosing snapshot.
type GetDashboardEditorStateResponse = {
  dashboardId: string;
  name: string;
  revision: number;
  visualRevision: number;
  thumbnailPublicationId: string | null;
  widgets: Omit<DashboardEditorState["widgets"][number], "dashboardId">[];
};

function createImportSessions(
  sessionSignal?: AbortSignal,
  operationSignal?: () => AbortSignal,
): ImportSessions {
  const base = "/datasets/import-sessions";
  const path = (id: string) => `${base}/${encodeURIComponent(id)}`;
  const send = <T>(url: string, options: RequestInit, timeoutMs?: number) =>
    request<T>(
      url,
      {
        ...options,
        signal: operationSignal
          ? AbortSignal.any([
              operationSignal(),
              ...(options.signal ? [options.signal] : []),
            ])
          : options.signal,
        headers: { "X-Aperture-Request": "fetch" },
      },
      sessionSignal,
      undefined,
      timeoutMs,
    );

  return {
    withOperationSignal: (signal) =>
      createImportSessions(sessionSignal, signal),
    workbook: {
      sheets: (id) => send(`${path(id)}/xlsx/worksheets`, {}, 65_000),
      range: (id, sheetName) =>
        send(
          `${path(id)}/xlsx/range?${new URLSearchParams({ sheetName })}`,
          {},
          65_000,
        ),
      preview: (id, expectedRevision, configuration, columnNames) =>
        send(
          `${path(id)}/xlsx/preview`,
          json({ expectedRevision, configuration, columnNames }),
          65_000,
        ),
      validate: (
        id,
        expectedRevision,
        columnTypes,
        manualCorrections,
        dateFormats,
      ) =>
        send(
          `${path(id)}/xlsx/validate`,
          json({
            expectedRevision,
            columnTypes,
            manualCorrections,
            dateFormats,
          }),
          310_000,
        ),
    },
    upload(file) {
      const body = new FormData();
      body.append("file", file);
      return send(
        `${base}/${/\.xlsx$/i.test(file.name) ? "xlsx" : delimitedFormat(file).toLowerCase()}`,
        { method: "POST", body },
        5 * 60_000,
      );
    },
    rawPreview(id, configuration, offset, signal) {
      const query = new URLSearchParams({
        encoding: configuration.encoding,
        skipLeadingLines: String(configuration.skipLeadingLines),
        offset: String(offset),
      });
      return send(`${path(id)}/raw-preview?${query}`, { signal }, 65_000);
    },
    preview: (id, expectedRevision, configuration, columnNames, encoding) =>
      send(
        `${path(id)}/preview`,
        json({ expectedRevision, configuration, columnNames, encoding }),
        65_000,
      ),
    validate: (id, expectedRevision, columnTypes, repairs, dateFormats) =>
      send(
        `${path(id)}/validate`,
        json({
          expectedRevision,
          columnTypes,
          dateFormats,
          ...repairs,
          fragmentCorrections: repairs?.fragmentCorrections?.map(
            ({ offset, originalText, replacement }) => ({
              offset,
              originalText,
              replacement,
            }),
          ),
        }),
        310_000,
      ),
    confirm: (id, expectedRevision, datasetName) =>
      send(`${path(id)}/confirm`, json({ expectedRevision, datasetName })),
    cancel: (id) => send(path(id), { method: "DELETE" }),
  };
}

export function createApiAdapter(sessionSignal?: AbortSignal): DataAdapter {
  const send = <T>(path: string, options?: RequestInit) =>
    request<T>(path, options, sessionSignal);

  return {
    listDatasets(params) {
      const {
        page,
        pageSize,
        search,
        readyOnly,
        statuses,
        sort,
        quality,
        datasetType,
        updated,
      } = normalizeDatasetListParams(params);
      if (datasetType === "Prepared") {
        return Promise.resolve({
          items: [],
          page: 1,
          pageSize,
          totalCount: 0,
          totalPages: 1,
        });
      }

      const query = new URLSearchParams({
        page: String(page),
        pageSize: String(pageSize),
      });
      if (search) query.set("search", search);
      if (readyOnly) query.set("readyOnly", "true");
      for (const status of statuses) query.append("status", status);
      for (const filter of quality) query.append("quality", filter);
      for (const range of updated) query.append("updated", range);
      if (sort !== "Newest") query.set("sort", sort);
      return send<PagedResult<DatasetListItem>>(`/datasets?${query}`);
    },
    getDataset: (datasetId) => send<DatasetDetails>(datasetPath(datasetId)),
    renameDataset: (datasetId, name) =>
      send<void>(datasetPath(datasetId), json({ name }, "PATCH")),
    getDatasetUsage: (datasetId) =>
      send<DatasetUsageDashboard[]>(`${datasetPath(datasetId)}/usage`),
    getImportStatus: (datasetId) =>
      send<ImportStatus>(`${datasetPath(datasetId)}/import-status`),
    getProfile: (datasetId) =>
      send<DatasetProfile>(`${datasetPath(datasetId)}/profile`),
    getDatasetRows: (datasetId, page, pageSize) =>
      send<DatasetRowsPage>(
        `${datasetPath(datasetId)}/rows?page=${page}&pageSize=${pageSize}`,
      ),
    importSessions: createImportSessions(sessionSignal),
    deleteDataset: (datasetId) =>
      send<void>(datasetPath(datasetId), { method: "DELETE" }),
    async query(datasetId, config) {
      return (
        await send<{ items: QueryItem[] }>(
          `${datasetPath(datasetId)}/query`,
          json(config),
        )
      ).items;
    },
    listDashboards(params, signal) {
      const { page, pageSize, search, content, datasetIds, updated, sort } =
        normalizeDashboardListParams(params);
      const query = new URLSearchParams({
        page: String(page),
        pageSize: String(pageSize),
      });
      if (search) query.set("search", search);
      for (const filter of content) query.append("content", filter);
      for (const id of datasetIds) query.append("datasetId", id);
      for (const range of updated) query.append("updated", range);
      if (sort !== "LastUpdated") query.set("sort", sort);
      return send<PagedResult<DashboardListItem>>(`/dashboards?${query}`, {
        signal,
      });
    },
    getDashboard: (dashboardId) =>
      send<DashboardDetails>(dashboardPath(dashboardId)),
    async getDashboardEditorState(dashboardId, signal) {
      const response = await send<GetDashboardEditorStateResponse>(
        `${dashboardPath(dashboardId)}/editor-state`,
        { signal },
      );

      return {
        dashboard: {
          id: response.dashboardId,
          name: response.name,
          revision: response.revision,
          visualRevision: response.visualRevision,
          thumbnailPublicationId: response.thumbnailPublicationId,
        },
        widgets: response.widgets.map((widget) => ({
          ...widget,
          dashboardId: response.dashboardId,
        })),
      };
    },
    getDashboardThumbnail(dashboardId, publicationId, options) {
      const path = `${dashboardPath(dashboardId)}/thumbnail`;
      const url = publicationId
        ? `${path}?publicationId=${encodeURIComponent(publicationId)}`
        : path;
      return request(
        url,
        { ...options, cache: "no-cache" },
        sessionSignal,
        (response) => response.blob(),
      );
    },
    publishDashboardThumbnail(dashboardId, image, condition) {
      return send(`${dashboardPath(dashboardId)}/thumbnail`, {
        method: "PUT",
        body: image,
        headers: {
          "Content-Type": "image/webp",
          "X-Visual-Revision": String(condition.visualRevision),
          "X-Previous-Publication-Id":
            condition.previousPublicationId ?? "none",
        },
      });
    },
    createDashboard: (name) =>
      send<{ id: string }>("/dashboards", json({ name })),
    renameDashboard: (dashboardId, name) =>
      send<void>(dashboardPath(dashboardId), json({ name }, "PATCH")),
    duplicateDashboard: (dashboardId, name) =>
      send<{ id: string }>(
        `${dashboardPath(dashboardId)}/duplicate`,
        json({ name }),
      ),
    deleteDashboard: (dashboardId) =>
      send<void>(dashboardPath(dashboardId), { method: "DELETE" }),
    listWidgets: (dashboardId) => send<Widget[]>(widgetsPath(dashboardId)),
    updateDashboardWidgets: (dashboardId, updates, expectedRevision) =>
      send<UpdateDashboardWidgetsResponse>(
        widgetsPath(dashboardId),
        json({ widgets: updates, expectedRevision }, "PUT"),
      ),
    async widgetData(dashboardId, widgetId) {
      return (
        await send<{ items: QueryItem[] }>(
          `${widgetsPath(dashboardId, widgetId)}/data`,
        )
      ).items;
    },
  };
}
