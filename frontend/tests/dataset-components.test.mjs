import test, { after, before } from "node:test";
import assert from "node:assert/strict";
import { createElement as h } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { MantineProvider } from "@mantine/core";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { createServer } from "vite";
import react from "@vitejs/plugin-react";
import { queryKeys } from "../src/data/queryKeys.ts";
import { demoAdapter } from "../src/mocks/adapter.ts";
import { createSeed } from "../src/mocks/seed.ts";
import { DEMO_STORAGE_KEY } from "../src/mocks/store.ts";

let vite;
let DataPage;
let DatasetSelect;
let SessionContext;
let useImportDataset;
let useRenameDataset;
let useDeleteDataset;
let useCreateDashboard;
let useDeleteDashboard;
let DashboardsPage;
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
  ({ SessionContext } = await vite.ssrLoadModule(
    "/src/session/SessionContext.ts",
  ));
  ({ useCreateDashboard, useDeleteDashboard } = await vite.ssrLoadModule(
    "/src/features/dashboards/hooks.ts",
  ));
  ({ DashboardsPage } = await vite.ssrLoadModule(
    "/src/features/analytics/pages/DashboardsPage.tsx",
  ));
  ({ DashboardThumbnail } = await vite.ssrLoadModule(
    "/src/features/analytics/components/DashboardThumbnail.tsx",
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

function render(element, client, { url = "/", path = "/", adapter = {} } = {}) {
  return renderToStaticMarkup(
    h(
      MantineProvider,
      null,
      h(
        QueryClientProvider,
        { client },
        h(
          SessionContext.Provider,
          { value: { mode: "api", adapter, cacheScope } },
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
  createdAtUtc: "2026-11-26T00:00:00Z",
  currentVersion: {
    id: "version",
    versionNumber: 1,
    originalFileName: "source.csv",
    rowCount: 7,
    columnCount: 2,
  },
};
const summary = { totalCount: 125, readyCount: 110, totalRows: 850000 };

test("DataPage reads search, readiness and pagination from URL and displays global statistics", async () => {
  const client = queryClient();
  const calls = [];
  const page = {
    items: [ready],
    page: 2,
    pageSize: 50,
    totalCount: 55,
    totalPages: 2,
  };
  const key = queryKeys.datasets.page(cacheScope, 2, 50, "Łódź", true);
  client.setQueryData(key, page);
  client.setQueryData(queryKeys.datasets.summary(cacheScope), summary);
  try {
    const html = render(h(DataPage), client, {
      path: "/data",
      url: "/data?page=2&pageSize=50&search=%20Łódź%20&readyOnly=true",
      adapter: {
        listDatasets: async (...args) => {
          calls.push(args);
          return page;
        },
      },
    });
    assert.match(html, /Matching datasets/);
    assert.match(html, /Visible source/);
    assert.match(html, /850,000/);
    assert.match(html, /across your account/);
    const summaryQuery = client.getQueryCache().find({
      queryKey: queryKeys.datasets.summary(cacheScope),
      exact: true,
    });
    assert.notEqual(summaryQuery.options.enabled, false);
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
          readyOnly: true,
          statuses: [],
          quality: [],
          sort: "Newest",
        },
      ],
    ]);
  } finally {
    client.clear();
  }
});

test("empty search results keep search and clear-filter controls available", () => {
  const client = queryClient();
  client.setQueryData(
    queryKeys.datasets.page(cacheScope, 1, 25, "missing", true),
    {
      items: [],
      page: 1,
      pageSize: 25,
      totalCount: 0,
      totalPages: 1,
    },
  );
  client.setQueryData(queryKeys.datasets.summary(cacheScope), summary);
  try {
    const html = render(h(DataPage), client, {
      path: "/data",
      url: "/data?search=missing&readyOnly=true",
    });
    assert.match(html, /No datasets found/);
    assert.match(html, /aria-label="Search datasets"/);
    assert.match(html, /value="missing"/);
    assert.match(html, /Clear filters/);
    assert.doesNotMatch(html, /Import your first dataset/);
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
          sort: "Newest",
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
    queryKeys.datasets.summary(cacheScope),
  ];
  const otherKey = queryKeys.datasets.summary("api:other:1");
  client.setQueryData(otherKey, summary);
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
        importCsv: async (file) => {
          calls.push(["import", file.name]);
          return { datasetId: "new-dataset" };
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
    await operations.import.mutateAsync(new File(["a,b\n1,2"], "sales.csv"));
    for (const key of keys)
      assert.equal(client.getQueryState(key).isInvalidated, true);

    for (const key of keys) client.setQueryData(key, {});
    const detailKey = queryKeys.datasets.detail(cacheScope, "new-dataset");
    const profileKey = queryKeys.datasets.profile(cacheScope, "new-dataset");
    const usageKey = queryKeys.datasets.usage(cacheScope, "new-dataset");
    client.setQueryData(detailKey, ready);
    client.setQueryData(profileKey, {});
    client.setQueryData(usageKey, []);

    await operations.rename.mutateAsync({
      datasetId: "new-dataset",
      name: "Updated",
    });
    for (const key of [...keys, detailKey, profileKey])
      assert.equal(client.getQueryState(key).isInvalidated, true);

    await operations.remove.mutateAsync("new-dataset");
    assert.equal(client.getQueryData(usageKey), undefined);
    for (const key of keys)
      assert.equal(client.getQueryState(key).isInvalidated, true);
    assert.equal(client.getQueryData(detailKey), undefined);
    assert.equal(client.getQueryState(otherKey).isInvalidated, false);
    assert.deepEqual(calls, [
      ["import", "sales.csv"],
      ["rename", "new-dataset", "Updated"],
      ["delete", "new-dataset"],
    ]);
  } finally {
    client.clear();
  }
});

test("dashboard library uses URL pages, server totals and account-level links", () => {
  const client = queryClient();
  client.setQueryData(queryKeys.dashboards.page(cacheScope, 2, 25), {
    page: 2,
    pageSize: 25,
    totalCount: 26,
    totalPages: 2,
    items: [
      {
        id: "board",
        name: "Second page dashboard",
        createdAtUtc: "2026-11-26T00:00:00Z",
      },
    ],
  });
  try {
    const markup = render(h(DashboardsPage), client, {
      path: "/dashboards",
      url: "/dashboards?page=2&pageSize=25",
    });
    assert.match(markup, /Second page dashboard/);
    assert.match(markup, /26 dashboards/);
    const listQuery = client.getQueryCache().find({
      queryKey: queryKeys.dashboards.page(cacheScope, 2, 25),
      exact: true,
    });
    assert.notEqual(listQuery.options.enabled, false);
    assert.match(markup, /Dashboard pages/);
    assert.match(markup, /Dashboards per page/);
    assert.match(markup, /aria-label="Filter dashboards on this page"/);
    assert.match(markup, /href="\/dashboards\/board\/edit"/);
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
  const isolated = ["api:other:1", "demo:owner:1", "api:owner:2"].map((scope) =>
    queryKeys.dashboards.page(scope, 1, 25),
  );
  let operations;
  function Mutations() {
    operations = { create: useCreateDashboard(), remove: useDeleteDashboard() };
    return null;
  }
  try {
    render(h(Mutations), client, {
      adapter: {
        createDashboard: async () => dashboard,
        deleteDashboard: async () => {},
      },
    });
    for (const key of [...pages, ...isolated]) client.setQueryData(key, {});
    await operations.create.mutateAsync("Dashboard");
    for (const key of pages)
      assert.equal(client.getQueryState(key).isInvalidated, true);
    assert.deepEqual(client.getQueryData(detail), dashboard);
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
    queryKeys.datasets.summary(cacheScope),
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
      (await demoAdapter.getDatasetsSummary()).totalCount,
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

test("dashboard thumbnail distinguishes loading, empty and failed previews", async () => {
  const cases = [
    { error: null, text: /Your next story starts here/, attempts: 1 },
    {
      error: new ApiError("Missing", 404),
      text: /Dashboard unavailable/,
      attempts: 1,
    },
    {
      error: new ApiError("Server error", 500),
      text: /Could not load preview/,
      attempts: 2,
    },
    {
      error: new Error("Network error"),
      text: /Could not load preview/,
      attempts: 2,
    },
  ];

  for (const { error, text, attempts } of cases) {
    const client = queryClient();
    const queryKey = queryKeys.dashboards.widgets(cacheScope, "board");
    client.setQueryDefaults(queryKey, { retryDelay: 0, retryOnMount: false });

    let calls = 0;
    const adapter = {
      async listWidgets() {
        calls++;
        if (error) throw error;
        return [];
      },
    };
    const thumbnail = h(DashboardThumbnail, {
      dashboardId: "board",
    });

    try {
      assert.match(render(thumbnail, client, { adapter }), /Loading canvas/);

      const query = client.getQueryCache().find({ queryKey, exact: true });
      assert.ok(query);
      if (error) {
        await assert.rejects(query.fetch(), (actual) => actual === error);
      } else {
        await query.fetch();
      }

      const markup = render(thumbnail, client, { adapter });
      assert.match(markup, text);
      if (error) assert.doesNotMatch(markup, /Your next story starts here/);
      assert.equal(calls, attempts);
    } finally {
      client.clear();
    }
  }
});
