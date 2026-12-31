import test, { after, before } from "node:test";
import assert from "node:assert/strict";
import { createElement as h } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { MantineProvider } from "@mantine/core";
import {
  QueryClient,
  QueryClientProvider,
  QueryObserver,
} from "@tanstack/react-query";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { createServer } from "vite";
import react from "@vitejs/plugin-react";
import {
  dashboardCopyName,
  normalizeDashboardName,
} from "../src/data/dashboardName.ts";
import { normalizeDatasetName } from "../src/data/datasetName.ts";
import { hasActiveImport } from "../src/features/data/datasetLibraryActions.ts";
import { queryKeys } from "../src/data/queryKeys.ts";
import { demoAdapter } from "../src/mocks/adapter.ts";
import { createSeed } from "../src/mocks/seed.ts";
import { DEMO_STORAGE_KEY } from "../src/mocks/store.ts";

let vite;
let DataPage;
let DatasetSelect;
let DatasetDetailsDialog;
let ImportFailureDialog;
let DashboardDetailsDialog;
let SessionContext;
let useImportDataset;
let useRenameDataset;
let useDeleteDataset;
let useCreateDashboard;
let useDeleteDashboard;
let useDuplicateDashboard;
let useRenameDashboard;
let DashboardsPage;
let DashboardCard;
let DashboardThumbnail;
let ApiError;
let AppLayout;

before(async () => {
  vite = await createServer({
    configFile: false,
    plugins: [react()],
    optimizeDeps: { noDiscovery: true, include: [] },
    server: { middlewareMode: true, watch: null, hmr: false },
    appType: "custom",
  });
  ({ DataPage } = await vite.ssrLoadModule(
    "/src/features/data/pages/DataPage.tsx",
  ));
  ({ DatasetSelect } = await vite.ssrLoadModule(
    "/src/features/data/components/DatasetSelect.tsx",
  ));
  ({ DatasetDetailsDialog } = await vite.ssrLoadModule(
    "/src/features/data/components/DatasetDetailsDialog.tsx",
  ));
  ({ ImportFailureDialog } = await vite.ssrLoadModule(
    "/src/features/data/components/ImportFailureDialog.tsx",
  ));
  ({ DashboardDetailsDialog } = await vite.ssrLoadModule(
    "/src/features/dashboards/DashboardDetailsDialog.tsx",
  ));
  ({ SessionContext } = await vite.ssrLoadModule(
    "/src/session/SessionContext.ts",
  ));
  ({
    useCreateDashboard,
    useDeleteDashboard,
    useDuplicateDashboard,
    useRenameDashboard,
  } = await vite.ssrLoadModule("/src/features/dashboards/hooks.ts"));
  ({ DashboardsPage } = await vite.ssrLoadModule(
    "/src/features/analytics/pages/DashboardsPage.tsx",
  ));
  ({ DashboardThumbnail } = await vite.ssrLoadModule(
    "/src/features/analytics/components/DashboardThumbnail.tsx",
  ));
  ({ DashboardCard } = await vite.ssrLoadModule(
    "/src/features/analytics/components/DashboardCard.tsx",
  ));
  ({ ApiError } = await vite.ssrLoadModule("/src/data/api.ts"));
  ({ default: AppLayout } = await vite.ssrLoadModule(
    "/src/layout/AppLayout.tsx",
  ));
  ({ useImportDataset, useRenameDataset, useDeleteDataset } =
    await vite.ssrLoadModule("/src/features/data/hooks.ts"));
});

after(async () => {
  await vite?.close();
});

const cacheScope = "api:owner:1";

function queryClient() {
  return new QueryClient({
    defaultOptions: { queries: { retry: false, staleTime: Infinity } },
  });
}

function render(
  element,
  client,
  { url = "/", path = "/", adapter = {}, scope = cacheScope, mantineEnv } = {},
) {
  return renderToStaticMarkup(
    h(
      MantineProvider,
      { env: mantineEnv },
      h(
        QueryClientProvider,
        { client },
        h(
          SessionContext.Provider,
          { value: { mode: "api", adapter, cacheScope: scope } },
          h(
            MemoryRouter,
            { initialEntries: [url] },
            h(Routes, null, h(Route, { path, element })),
          ),
        ),
      ),
    ),
  );
}

const ready = {
  id: "on-page",
  name: "Visible source",
  sourceFormat: "CSV",
  datasetType: "Original",
  status: "Ready",
  latestImportStatus: "Failed",
  qualityIssueCount: 1,
  createdAtUtc: "2026-11-26T00:00:00Z",
  currentVersion: {
    id: "version",
    versionNumber: 1,
    originalFileName: "source.csv",
    rowCount: 7,
    columnCount: 2,
  },
};

test("dataset and dashboard dialogs display CSV, TSV and an unknown source format", () => {
  const client = queryClient();
  const sources = [
    ready,
    { ...ready, id: "tsv", name: "TSV source", sourceFormat: "TSV" },
    { ...ready, id: "unknown", name: "Unknown source", sourceFormat: null },
  ];
  const dashboard = {
    id: "dashboard",
    name: "Mixed sources",
    widgetCount: 3,
    createdAtUtc: ready.createdAtUtc,
  };
  const labels = ["CSV", "TSV", "Unknown format"];
  const options = { mantineEnv: "test" };
  try {
    for (const [index, dataset] of sources.entries()) {
      client.setQueryData(
        queryKeys.datasets.detail(cacheScope, dataset.id),
        dataset,
      );
      client.setQueryData(queryKeys.datasets.usage(cacheScope, dataset.id), []);
      const details = render(
        h(DatasetDetailsDialog, { dataset, onClose() {} }),
        client,
        options,
      );
      assert.ok(details.includes(`Original dataset · ${labels[index]}`));
      const failure = render(
        h(ImportFailureDialog, { dataset, onClose() {} }),
        client,
        options,
      );
      assert.ok(failure.includes(`<dd>${labels[index]}</dd>`));
    }

    client.setQueryData(queryKeys.dashboards.detail(cacheScope, dashboard.id), {
      ...dashboard,
      datasets: sources,
    });
    const details = render(
      h(DashboardDetailsDialog, { dashboard, onClose() {} }),
      client,
      options,
    );
    for (const label of labels)
      assert.ok(details.includes(`Original · ${label}`));
    assert.match(details, /lucide-file-text/);
    assert.match(details, /lucide-file-question-mark/);
  } finally {
    client.clear();
  }
});

test("DataPage forwards URL filters, sort and pagination and renders saved quality", async () => {
  const client = queryClient();
  const calls = [];
  const page = {
    items: [
      ready,
      { ...ready, id: "tsv", name: "TSV source", sourceFormat: "TSV" },
      { ...ready, id: "unknown", name: "Unknown source", sourceFormat: null },
    ],
    page: 2,
    pageSize: 50,
    totalCount: 55,
    totalPages: 2,
  };
  const key = queryKeys.datasets.page(
    cacheScope,
    2,
    50,
    "Łódź",
    false,
    ["Ready"],
    "LastUpdated",
    ["HasIssues"],
    "Original",
    ["Last7Days"],
  );
  client.setQueryData(key, page);
  try {
    const html = render(h(DataPage), client, {
      path: "/data",
      url: "/data?page=2&pageSize=50&search=%20Łódź%20&status=Ready&quality=HasIssues&sort=LastUpdated&tab=Original&updated=Last7Days",
      adapter: {
        listDatasets: async (...args) => {
          calls.push(args);
          return page;
        },
      },
    });
    assert.match(html, /Visible source/);
    assert.match(html, />CSV<\/span>/);
    assert.match(html, /TSV source/);
    assert.match(html, /lucide-file-text/);
    assert.match(html, />TSV<\/span>/);
    assert.match(html, /Unknown source/);
    assert.match(html, /lucide-file-question-mark/);
    assert.match(html, />Unknown format<\/span>/);
    assert.match(html, /1 issue found/);
    assert.match(html, /Remove filter: Has issues/);
    assert.match(html, /Showing 51–55 of 55 datasets/);
    assert.match(html, /Last updated/);
    assert.match(html, /Remove filter: Last 7 days/);
    assert.doesNotMatch(html, />Failed</);
    assert.match(html, /50 per page/);
    assert.doesNotMatch(html, /rows on this page|Filters the current page/);
    const query = client.getQueryCache().find({ queryKey: key, exact: true });
    assert.notEqual(query.options.enabled, false);
    await query.options.queryFn();
    assert.deepEqual(calls, [
      [
        {
          page: 2,
          pageSize: 50,
          search: "Łódź",
          readyOnly: false,
          statuses: ["Ready"],
          quality: ["HasIssues"],
          updated: ["Last7Days"],
          sort: "LastUpdated",
          datasetType: "Original",
        },
      ],
    ]);
  } finally {
    client.clear();
  }
});

test("library keeps the previous page only within the same account session", async () => {
  const client = queryClient();
  const firstKey = queryKeys.datasets.page(cacheScope, 1, 25);
  const nextKey = queryKeys.datasets.page(cacheScope, 2, 25);
  client.setQueryData(firstKey, {
    items: [ready],
    page: 1,
    pageSize: 25,
    totalCount: 26,
    totalPages: 2,
  });

  const nextPage = {
    items: [{ ...ready, id: "another-dataset" }],
    page: 2,
    pageSize: 25,
    totalCount: 26,
    totalPages: 2,
  };
  let finishRequest;
  const response = new Promise((resolve) => {
    finishRequest = resolve;
  });
  const options = {
    path: "/data",
    url: "/data",
    adapter: { listDatasets: () => response },
  };
  const page = h(DataPage);
  const cache = client.getQueryCache();
  render(page, client, options);
  const observer = new QueryObserver(
    client,
    cache.find({ queryKey: firstKey }).options,
  );
  const stop = observer.subscribe(() => {});

  try {
    render(page, client, { ...options, url: "/data?page=2" });
    observer.setOptions(cache.find({ queryKey: nextKey }).options);
    const previous = observer.getCurrentResult();
    assert.equal(previous.isPlaceholderData, true);
    assert.deepEqual(previous.data.items, [ready]);

    const pending = observer.refetch();
    finishRequest(nextPage);
    await pending;
    const current = observer.getCurrentResult();
    assert.equal(current.isPlaceholderData, false);
    assert.deepEqual(current.data, nextPage);

    for (const scope of [
      "api:other-owner:2",
      "api:owner:3",
      "demo:demo-user:4",
    ]) {
      render(page, client, { ...options, scope, url: "/data?page=2" });
      observer.setOptions(
        cache.find({ queryKey: queryKeys.datasets.page(scope, 2, 25) }).options,
      );
      assert.equal(observer.getCurrentResult().data, undefined);
      assert.equal(observer.getCurrentResult().isPlaceholderData, false);
    }
  } finally {
    stop();
    client.clear();
  }
});

test("dataset rename counts Unicode code points and matches server whitespace rules", () => {
  const valid = "🧪".repeat(200);
  assert.deepEqual(normalizeDatasetName(`\u0085 ${valid}\u2003`), {
    name: valid,
    error: null,
  });
  assert.match(normalizeDatasetName(valid + "x").error, /200 characters/);
  assert.match(
    normalizeDatasetName("\u0085\u2003").error,
    /Enter a dataset name/,
  );
  assert.match(normalizeDatasetName("data\0set").error, /null character/);
  assert.equal(normalizeDatasetName("\ufeffname").name, "\ufeffname");
});

test("default duplicate name fits the shared Unicode name limit", () => {
  const original = "🧪".repeat(100);
  const copy = dashboardCopyName(original);
  assert.equal(copy, "🧪".repeat(93) + " (copy)");
  assert.equal([...copy].length, 100);
  assert.deepEqual(normalizeDashboardName("  " + copy + "  "), {
    name: copy,
    error: null,
  });
  assert.match(normalizeDashboardName(original + "🧪").error, /100 characters/);
  assert.match(normalizeDashboardName("Hidden\0name").error, /null character/);
});

test("a ready dataset with a pending publication is still protected from deletion", () => {
  assert.equal(hasActiveImport(ready), false);
  assert.equal(
    hasActiveImport({ ...ready, latestImportStatus: "Pending" }),
    true,
  );
  assert.equal(
    hasActiveImport({ ...ready, latestImportStatus: "Running" }),
    true,
  );
  assert.equal(
    hasActiveImport({
      ...ready,
      status: "Importing",
      latestImportStatus: null,
    }),
    true,
  );
});

test("empty search results keep search and clear-filter controls available", () => {
  const client = queryClient();
  client.setQueryData(
    queryKeys.datasets.page(cacheScope, 1, 25, "missing", false, ["Ready"]),
    {
      items: [],
      page: 1,
      pageSize: 25,
      totalCount: 0,
      totalPages: 1,
    },
  );
  try {
    const html = render(h(DataPage), client, {
      path: "/data",
      url: "/data?search=missing&status=Ready",
    });
    assert.match(html, /No matching datasets/);
    assert.match(html, /aria-label="Search datasets"/);
    assert.match(html, /value="missing"/);
    assert.match(html, /Clear filters/);
    assert.match(html, /Remove filter: Ready/);
  } finally {
    client.clear();
  }
});

test("library distinguishes loading, server errors and an empty Prepared tab", async () => {
  const client = queryClient();
  const url = "/data?tab=Prepared";
  const page = h(DataPage);
  const key = queryKeys.datasets.page(
    cacheScope,
    1,
    25,
    "",
    false,
    [],
    "Newest",
    [],
    "Prepared",
  );
  client.setQueryDefaults(key, { retryOnMount: false });
  const error = new ApiError("Server error", 500);
  const options = {
    path: "/data",
    url,
    adapter: {
      listDatasets: async () => {
        throw error;
      },
    },
  };

  try {
    assert.match(render(page, client, options), /Loading datasets/);
    const query = client.getQueryCache().find({ queryKey: key, exact: true });
    assert.ok(query);
    await assert.rejects(query.fetch(), (actual) => actual === error);
    const failed = render(page, client, options);
    assert.match(failed, /Could not load datasets/);
    assert.doesNotMatch(failed, /No prepared datasets yet/);

    client.setQueryData(key, {
      items: [],
      page: 1,
      pageSize: 25,
      totalCount: 0,
      totalPages: 1,
    });
    const prepared = render(page, client, options);
    assert.match(prepared, /No prepared datasets yet/);
    assert.doesNotMatch(prepared, /Import data/);
  } finally {
    client.clear();
  }
});

test("library distinguishes quality results and only opens ready datasets", () => {
  const longName =
    "Regional sales and reconciliation " + "across quarters ".repeat(9);
  const client = queryClient();
  const key = queryKeys.datasets.page(cacheScope, 1, 25);
  client.setQueryData(key, {
    items: [
      { ...ready, qualityIssueCount: null },
      {
        ...ready,
        id: "no-issues",
        name: longName,
        latestImportStatus: "Failed",
        qualityIssueCount: 0,
      },
      {
        ...ready,
        id: "running-item",
        name: "Running import",
        currentVersion: null,
        status: "Importing",
      },
      {
        ...ready,
        id: "failed-item",
        name: "Failed import",
        currentVersion: null,
        status: "Failed",
      },
    ],
    page: 1,
    pageSize: 25,
    totalCount: 4,
    totalPages: 1,
  });

  try {
    const markup = render(h(DataPage), client, { path: "/data", url: "/data" });
    assert.match(markup, /Not assessed/);
    assert.match(markup, />No missing values<\/span>/);
    assert.ok(
      markup.includes(`class="aperture-resource-name">${longName}</span>`),
    );
    assert.match(markup, /href="\/data\/no-issues"/);
    assert.match(markup, />Importing</);
    assert.match(markup, />Failed</);
    assert.match(markup, /href="\/data\/on-page"/);
    assert.doesNotMatch(markup, /href="\/data\/(running-item|failed-item)"/);
    const query = client.getQueryCache().find({ queryKey: key, exact: true });
    assert.equal(query.options.refetchInterval(query), 4000);
  } finally {
    client.clear();
  }
});

test("source selector uses ready-only pages and loads an off-page selection by ID", async () => {
  const client = queryClient();
  const selected = {
    ...ready,
    id: "off-page",
    name: "Previously chosen source",
  };
  const calls = [];
  const page = {
    items: [ready],
    page: 1,
    pageSize: 25,
    totalCount: 26,
    totalPages: 2,
  };
  const key = queryKeys.datasets.page(cacheScope, 1, 25, "", true);
  const detailKey = queryKeys.datasets.detail(cacheScope, selected.id);
  client.setQueryData(key, page);
  client.setQueryData(detailKey, selected);
  try {
    const html = render(
      h(DatasetSelect, {
        value: selected.id,
        onChange() {},
      }),
      client,
      {
        adapter: {
          listDatasets: async (...args) => {
            calls.push(["list", ...args]);
            return page;
          },
          getDataset: async (...args) => {
            calls.push(["detail", ...args]);
            return selected;
          },
        },
      },
    );
    assert.match(html, /value="Previously chosen source"/);
    assert.match(html, /value="off-page"/);
    assert.match(html, /Dataset source pages/);
    assert.doesNotMatch(html, /displayed options only/);
    await client
      .getQueryCache()
      .find({ queryKey: key, exact: true })
      .options.queryFn();
    await client
      .getQueryCache()
      .find({ queryKey: detailKey, exact: true })
      .options.queryFn();
    assert.deepEqual(calls, [
      [
        "list",
        {
          page: 1,
          pageSize: 25,
          search: "",
          readyOnly: true,
          statuses: [],
          quality: [],
          updated: [],
          sort: "Newest",
          datasetType: "All",
        },
      ],
      ["detail", "off-page"],
    ]);
  } finally {
    client.clear();
  }
});

test("source selector preserves a previously selected source that is not ready", () => {
  const client = queryClient();
  const selected = {
    ...ready,
    id: "pending-source",
    name: "Pending source",
    currentVersion: null,
  };
  client.setQueryData(queryKeys.datasets.page(cacheScope, 1, 25, "", true), {
    items: [],
    page: 1,
    pageSize: 25,
    totalCount: 0,
    totalPages: 1,
  });
  client.setQueryData(
    queryKeys.datasets.detail(cacheScope, selected.id),
    selected,
  );
  try {
    const html = render(
      h(DatasetSelect, {
        value: selected.id,
        onChange() {},
      }),
      client,
    );
    assert.match(html, /value="Pending source \(not ready\)"/);
    assert.match(html, /value="pending-source"/);
    assert.match(html, /No ready datasets are available/);
  } finally {
    client.clear();
  }
});

test("dataset mutations refresh all filtered pages and invalidate affected metadata", async () => {
  const client = queryClient();
  const keys = [
    queryKeys.datasets.page(cacheScope, 1, 25),
    queryKeys.datasets.page(cacheScope, 2, 50, "sales", true),
    queryKeys.datasets.page(cacheScope, 1, 25, "revenue", false),
  ];
  const otherKey = queryKeys.datasets.page("api:other:1", 1, 25);
  client.setQueryData(otherKey, {});
  let operations;
  function Mutations() {
    operations = {
      import: useImportDataset(),
      rename: useRenameDataset(),
      remove: useDeleteDataset(),
    };
    return null;
  }
  const calls = [];
  try {
    render(h(Mutations), client, {
      adapter: {
        importSessions: {
          confirm: async (id, revision, name) => {
            calls.push(["import", id, revision, name]);
            return { datasetId: "new-dataset" };
          },
        },
        listDashboards: async () => ({
          items: [],
          page: 1,
          pageSize: 25,
          totalCount: 0,
          totalPages: 1,
        }),
        renameDataset: async (datasetId, name) => {
          calls.push(["rename", datasetId, name]);
        },
        deleteDataset: async (datasetId) => {
          calls.push(["delete", datasetId]);
        },
      },
    });
    for (const key of keys) client.setQueryData(key, {});
    await operations.import.mutateAsync({
      sessionId: "session",
      revision: 3,
      name: "Sales",
    });
    for (const key of keys)
      assert.equal(client.getQueryState(key).isInvalidated, true);

    for (const key of keys) client.setQueryData(key, {});
    const detailKey = queryKeys.datasets.detail(cacheScope, "new-dataset");
    const profileKey = queryKeys.datasets.profile(cacheScope, "new-dataset");
    const usageKey = queryKeys.datasets.usage(cacheScope, "new-dataset");
    client.setQueryData(detailKey, ready);
    client.setQueryData(profileKey, {});
    client.setQueryData(usageKey, []);
    const dashboardDetail = queryKeys.dashboards.detail(cacheScope, "board");
    const otherDetail = queryKeys.dashboards.detail("api:other:1", "board");
    client.setQueryData(dashboardDetail, {});
    client.setQueryData(otherDetail, {});

    await operations.rename.mutateAsync({
      datasetId: "new-dataset",
      name: "Updated",
    });
    for (const key of [...keys, detailKey, profileKey, dashboardDetail])
      assert.equal(client.getQueryState(key).isInvalidated, true);

    assert.equal(client.getQueryState(otherDetail).isInvalidated, false);
    await operations.remove.mutateAsync("new-dataset");
    assert.equal(client.getQueryData(usageKey), undefined);
    for (const key of keys)
      assert.equal(client.getQueryState(key).isInvalidated, true);
    assert.equal(client.getQueryData(detailKey), undefined);
    assert.equal(client.getQueryState(otherKey).isInvalidated, false);
    assert.deepEqual(calls, [
      ["import", "session", 3, "Sales"],
      ["rename", "new-dataset", "Updated"],
      ["delete", "new-dataset"],
    ]);
  } finally {
    client.clear();
  }
});

test("dashboard library uses server-side URL criteria and needs only the list query", async () => {
  const client = queryClient();
  const calls = [];
  const filters = {
    search: "Sales",
    content: ["ContainsWidgets"],
    updated: ["Last7Days"],
    sort: "MostWidgets",
  };
  const key = queryKeys.dashboards.page(cacheScope, 2, 25, filters);
  const page = {
    page: 2,
    pageSize: 25,
    totalCount: 26,
    totalPages: 2,
    items: [
      {
        id: "board",
        name: "Second page dashboard",
        createdAtUtc: "2026-11-26T00:00:00Z",
        lastUpdatedAtUtc: null,
        widgetCount: 1,
        visualRevision: 7,
        thumbnailPublicationId: null,
      },
    ],
  };
  client.setQueryData(key, page);
  try {
    const markup = render(h(DashboardsPage), client, {
      path: "/dashboards",
      url: "/dashboards?page=2&pageSize=25&search=Sales&content=ContainsWidgets&updated=Last7Days&sort=MostWidgets",
      adapter: {
        listDashboards: async (params, signal) => {
          calls.push({ params, signal });
          return page;
        },
      },
    });
    assert.match(markup, /Second page dashboard/);
    assert.match(markup, /Showing 26–26 of 26 dashboards/);
    assert.match(markup, /Dashboard pagination/);
    assert.match(markup, /Dashboards per page/);
    assert.match(markup, /aria-label="Search dashboards"/);
    assert.match(markup, /href="\/dashboards\/board\/view"/);
    assert.match(markup, /Remove filter: Last 7 days/);
    const query = client.getQueryCache().find({ queryKey: key, exact: true });
    const thumbnailObservers = client
      .getQueryCache()
      .getAll()
      .filter((entry) => entry !== query);
    assert.deepEqual(
      thumbnailObservers.map((entry) => entry.queryKey),
      [
        queryKeys.dashboards.editorState(cacheScope, "board"),
        queryKeys.dashboards.writeWidgets(cacheScope, "board"),
        queryKeys.dashboards.thumbnailWork(cacheScope, "board"),
      ],
    );
    assert.ok(
      thumbnailObservers.every(
        (entry) => entry.isDisabled() && entry.state.fetchStatus === "idle",
      ),
    );
    assert.equal(query.options.placeholderData(page, query), page);
    assert.equal(
      query.options.placeholderData(page, {
        queryKey: ["dashboards", "other"],
      }),
      undefined,
    );
    const signal = new AbortController().signal;
    await query.options.queryFn({ signal });
    assert.deepEqual(calls, [
      { params: { page: 2, pageSize: 25, datasetIds: [], ...filters }, signal },
    ]);
  } finally {
    client.clear();
  }
});
test("workspace navigation marks the section for library, detail, and editor routes", () => {
  const routes = [
    ["/data", "/data", "/data"],
    ["/data/:datasetId", "/data/source", "/data"],
    ["/dashboards", "/dashboards", "/dashboards"],
    ["/dashboards/:dashboardId/edit", "/dashboards/board/edit", "/dashboards"],
    ["/dashboards/:dashboardId/view", "/dashboards/board/view", "/dashboards"],
  ];
  const client = queryClient();
  try {
    for (const [path, url, active] of routes) {
      const markup = render(h(AppLayout), client, { path, url });
      const links = markup.match(/<a [^>]*>/g) ?? [];
      assert.equal(
        links.filter((link) => link.includes('aria-current="page"')).length,
        1,
      );
      assert.ok(
        links.some(
          (link) =>
            link.includes('aria-current="page"') &&
            link.includes('href="' + active + '"'),
        ),
      );
      const navigation = markup.match(/<nav[^>]*>[^]*?<[/]nav>/)?.[0] ?? "";
      const destinations = Array.from(
        navigation.matchAll(/href="([^"]+)"/g),
        (match) => match[1],
      );
      assert.deepEqual(destinations, ["/data", "/dashboards"]);
      assert.ok(!markup.includes('href="/projects'));
    }
  } finally {
    client.clear();
  }
});

test("dashboard mutations refresh all pages and isolate mode, account and session", async () => {
  const client = queryClient();
  const dashboard = {
    id: "board",
    name: "Dashboard",
    createdAtUtc: "2026-11-26T00:00:00Z",
    revision: 7,
  };
  const pages = [
    queryKeys.dashboards.page(cacheScope, 1, 25),
    queryKeys.dashboards.page(cacheScope, 2, 50),
  ];
  const detail = queryKeys.dashboards.detail(cacheScope, dashboard.id);
  const widgets = queryKeys.dashboards.widgets(cacheScope, dashboard.id);
  const editorState = queryKeys.dashboards.editorState(
    cacheScope,
    dashboard.id,
  );
  const usage = queryKeys.datasets.usage(cacheScope, "dataset");
  const isolated = ["api:other:1", "demo:owner:1", "api:owner:2"].flatMap(
    (scope) => [
      queryKeys.dashboards.page(scope, 1, 25),
      queryKeys.datasets.usage(scope, "dataset"),
    ],
  );
  let operations;
  function Mutations() {
    operations = {
      create: useCreateDashboard(),
      remove: useDeleteDashboard(),
      rename: useRenameDashboard(),
      duplicate: useDuplicateDashboard(),
    };
    return null;
  }
  try {
    render(h(Mutations), client, {
      adapter: {
        createDashboard: async () => dashboard,
        deleteDashboard: async () => {},
        renameDashboard: async () => {},
        duplicateDashboard: async () => ({ id: "copy" }),
      },
    });
    for (const key of [...pages, ...isolated]) client.setQueryData(key, {});
    await operations.create.mutateAsync("Dashboard");
    for (const key of pages)
      assert.equal(client.getQueryState(key).isInvalidated, true);
    assert.equal(client.getQueryData(detail), undefined);
    client.setQueryData(detail, dashboard);

    for (const key of [...pages, usage, editorState])
      client.setQueryData(key, {});
    await operations.rename.mutateAsync({
      dashboardId: dashboard.id,
      name: "Renamed",
    });
    for (const key of [...pages, usage, detail, editorState])
      assert.equal(client.getQueryState(key).isInvalidated, true);

    for (const key of [...pages, usage]) client.setQueryData(key, {});
    await operations.duplicate.mutateAsync({
      dashboardId: dashboard.id,
      name: "Copy",
    });
    for (const key of [...pages, usage])
      assert.equal(client.getQueryState(key).isInvalidated, true);

    for (const key of [...pages, widgets, editorState])
      client.setQueryData(key, {});
    await operations.remove.mutateAsync(dashboard.id);
    for (const key of pages)
      assert.equal(client.getQueryState(key).isInvalidated, true);
    for (const key of isolated)
      assert.equal(client.getQueryState(key).isInvalidated, false);
    for (const key of [detail, widgets, editorState])
      assert.equal(client.getQueryData(key), undefined);
  } finally {
    client.clear();
  }
});

test("delete dataset skips usage scans and invalidates dependent caches", async () => {
  const client = queryClient();
  const calls = [];
  let remove;
  function Mutations() {
    remove = useDeleteDataset();
    return null;
  }
  const otherKey = queryKeys.dashboards.editorState(
    "api:other:1",
    "other-board",
  );
  const staleKeys = [
    queryKeys.datasets.page(cacheScope, 1, 25),
    queryKeys.datasets.page(cacheScope, 2, 50, "sales", true),
    queryKeys.dashboards.detail(cacheScope, "board"),
    queryKeys.dashboards.editorState(cacheScope, "board"),
    queryKeys.dashboards.widgets(cacheScope, "board"),
    queryKeys.dashboards.widgetData(cacheScope, "board", "widget"),
  ];
  const removedKeys = [
    queryKeys.datasets.detail(cacheScope, "source"),
    queryKeys.datasets.profile(cacheScope, "source"),
    queryKeys.datasets.importStatus(cacheScope, "source"),
    queryKeys.datasets.rows(cacheScope, "source", 1, 25),
    queryKeys.datasets.preparedPreview(cacheScope, "source", []),
    queryKeys.analytics.chartData(cacheScope, "source", {}),
  ];
  try {
    render(h(Mutations), client, {
      adapter: {
        listDashboards: async () => {
          throw new Error("Unexpected dashboard scan");
        },
        listWidgets: async () => {
          throw new Error("Unexpected widget scan");
        },
        deleteDataset: async (...args) => {
          calls.push(args);
        },
      },
    });
    for (const key of [...staleKeys, ...removedKeys, otherKey]) {
      client.setQueryData(key, {});
    }

    await remove.mutateAsync("source");

    assert.deepEqual(calls, [["source"]]);
    for (const key of staleKeys) {
      assert.equal(client.getQueryState(key)?.isInvalidated, true);
    }
    for (const key of removedKeys) {
      assert.equal(client.getQueryData(key), undefined);
    }
    assert.equal(client.getQueryState(otherKey)?.isInvalidated, false);
  } finally {
    client.clear();
  }
});

test("demo deletion detaches widgets and increments dashboard revisions", async () => {
  const state = createSeed();
  const dataset = state.datasets[0];
  assert.ok(dataset);
  const datasetId = dataset.dataset.id;
  const sourceDashboard = state.dashboards[0];
  assert.ok(sourceDashboard);
  const target = {
    ...sourceDashboard,
    id: crypto.randomUUID(),
    name: "Deletion test dashboard",
    revision: 5,
  };
  state.dashboards.push(target);
  const originalRevision = target.revision;
  const original = {
    id: crypto.randomUUID(),
    dashboardId: target.id,
    datasetId,
    type: "Kpi",
    title: "First chart",
    groupByColumn: "region",
    measureColumn: "amount",
    aggregation: "Count",
    layout: { x: 0, y: 0, width: 6, height: 14 },
    createdAtUtc: new Date().toISOString(),
  };
  const secondWidget = {
    ...original,
    id: crypto.randomUUID(),
    title: "Second chart",
    layout: { x: 6, y: 0, width: 6, height: 14 },
  };
  state.widgets.push(original, secondWidget);
  const priorRevisions = new Map(
    state.dashboards.map((board) => [board.id, board.revision]),
  );
  const affected = new Set(
    state.widgets
      .filter((w) => w.datasetId === datasetId)
      .map((w) => w.dashboardId),
  );

  const previous = Object.getOwnPropertyDescriptor(globalThis, "localStorage");
  const values = new Map([[DEMO_STORAGE_KEY, JSON.stringify(state)]]);
  Object.defineProperty(globalThis, "localStorage", {
    configurable: true,
    value: {
      getItem: (key) => values.get(key) ?? null,
      setItem: (key, value) => values.set(key, value),
    },
  });
  try {
    await demoAdapter.deleteDataset(datasetId);
    const after = await demoAdapter.getDashboardEditorState(target.id);
    assert.equal(after.dashboard.revision, originalRevision + 1);
    const detached = after.widgets.filter((widget) =>
      [original.id, secondWidget.id].includes(widget.id),
    );
    assert.equal(detached.length, 2);
    for (const widget of detached) {
      assert.equal(widget.datasetId, null);
      const before = widget.id === original.id ? original : secondWidget;
      assert.equal(widget.title, before.title);
      assert.deepEqual(widget.layout, before.layout);
    }
    for (const board of state.dashboards) {
      const actual = await demoAdapter.getDashboard(board.id);
      assert.equal(
        actual.revision,
        priorRevisions.get(board.id) + (affected.has(board.id) ? 1 : 0),
      );
    }
    assert.equal(
      (await demoAdapter.listDatasets()).totalCount,
      state.datasets.length - 1,
    );

    const updates = after.widgets.map((widget) => ({
      widgetId: widget.id,
      datasetId: widget.datasetId,
      type: widget.type,
      title: widget.title,
      groupByColumn: widget.groupByColumn,
      measureColumn: widget.measureColumn,
      aggregation: widget.aggregation,
      layout: widget.layout,
    }));
    const saved = await demoAdapter.updateDashboardWidgets(
      target.id,
      updates,
      after.dashboard.revision,
    );
    assert.equal(saved.revision, originalRevision + 2);

    await assert.rejects(
      demoAdapter.updateDashboardWidgets(
        target.id,
        [{ ...updates[0], widgetId: crypto.randomUUID(), datasetId: null }],
        saved.revision,
      ),
      /needs a dataset/,
    );
    await assert.rejects(
      demoAdapter.updateDashboardWidgets(
        target.id,
        [{ ...updates[0], datasetId }],
        saved.revision,
      ),
      /Reconnecting/,
    );
  } finally {
    if (previous) Object.defineProperty(globalThis, "localStorage", previous);
    else delete globalThis.localStorage;
  }
});

test("previous results keep the thumbnail under the same anchor without an actionable URL", () => {
  const client = queryClient();
  try {
    const dashboard = {
      id: "board",
      name: "Revenue",
      visualRevision: 7,
      widgetCount: 1,
      thumbnailPublicationId: "pub",
    };
    const card = (disabled) =>
      render(
        h(DashboardCard, { dashboard, disabled, onAction: assert.fail }),
        client,
      );
    const active = card(false);
    const previous = card(true);
    for (const html of [active, previous]) {
      assert.match(
        html,
        /<a [^>]*class="dashboard-card-link"[^>]*><div class="dashboard-thumbnail"/,
      );
    }
    assert.match(active, /<a [^>]*href="\/dashboards\/board\/view"/);
    assert.doesNotMatch(previous, /<a [^>]*href=/);
    assert.match(previous, /<a [^>]*aria-disabled="true"/);
    assert.match(previous, /<button [^>]*disabled/);
  } finally {
    client.clear();
  }
});

test("dashboard thumbnails show the right placeholder without issuing requests", () => {
  const client = queryClient();
  try {
    const dashboardId = "board";
    const props = { dashboardId, visualRevision: 7, publicationId: null };
    const empty = render(
      h(DashboardThumbnail, { ...props, widgetCount: 0 }),
      client,
    );
    assert.match(empty, /Empty dashboard/);
    assert.doesNotMatch(empty, /Preview unavailable/);

    const card = (options = {}, metadata = props) =>
      render(
        h(DashboardThumbnail, { ...metadata, widgetCount: 1 }),
        client,
        options,
      );
    const active = card();
    assert.match(active, /Preview unavailable/);
    assert.match(active, /lucide-image-off/);
    assert.doesNotMatch(active, /Empty dashboard/);

    const work = queryKeys.dashboards.thumbnailWork(cacheScope, dashboardId);
    client.setQueryData(work, {
      visualRevision: 7,
      previousPublicationId: null,
    });
    assert.match(card(), /dashboard-thumbnail-loading/);
    assert.doesNotMatch(card(), /Preview unavailable/);
    assert.match(
      card({}, { ...props, visualRevision: 8 }),
      /Preview unavailable/,
    );
    assert.match(card({ scope: "api:another-owner:2" }), /Preview unavailable/);

    // The local target may already be newer than the list.
    client.setQueryData(work, {
      token: "exit",
      pending: true,
      visualRevision: 6,
      previousPublicationId: null,
    });
    assert.match(card(), /dashboard-thumbnail-loading/);
    client.setQueryData(work, {
      token: "exit",
      visualRevision: 7,
      previousPublicationId: null,
      published: "p7",
    });
    const decoding = card();
    assert.match(decoding, /dashboard-thumbnail-loading/);
    assert.doesNotMatch(decoding, /Preview unavailable/);
    client.setQueryData(work, null);
    const write = queryKeys.dashboards.writeWidgets(cacheScope, dashboardId);
    client.setQueryData(write, { owner: "save", count: 6 });
    const published = { ...props, publicationId: "existing" };
    assert.match(card({}, published), /dashboard-thumbnail-loading/);
    client.setQueryData(write, null);
    assert.match(card({}, published), /data-thumbnail-state="loading"/);
    assert.doesNotMatch(card({}, published), /dashboard-thumbnail-loading/);
    assert.match(card(), /Preview unavailable/);
    assert.ok(
      client
        .getQueryCache()
        .getAll()
        .every((query) => query.state.fetchStatus === "idle"),
    );
  } finally {
    client.clear();
  }
});
