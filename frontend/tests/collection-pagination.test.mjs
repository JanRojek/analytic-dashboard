import test from "node:test";
import assert from "node:assert/strict";
import { createApiAdapter } from "../src/data/api.ts";
import { demoAdapter } from "../src/mocks/adapter.ts";
import { createSeed } from "../src/mocks/seed.ts";
import { DEMO_STORAGE_KEY } from "../src/mocks/store.ts";

const apiAdapter = createApiAdapter();

async function withDashboards(count, action) {
  const state = createSeed();
  const source = state.dashboards[0];
  state.dashboards = Array.from({ length: count }, (_, index) => ({
    ...source,
    id: `dashboards-${String(index).padStart(3, "0")}`,
    name: `Item ${index}`,
    createdAtUtc: "2026-11-26T00:00:00Z",
    revision: index + 1,
  }));
  const values = new Map([[DEMO_STORAGE_KEY, JSON.stringify(state)]]);
  const previous = Object.getOwnPropertyDescriptor(globalThis, "localStorage");
  Object.defineProperty(globalThis, "localStorage", {
    configurable: true,
    value: {
      getItem: (key) => values.get(key) ?? null,
      setItem: (key, value) => values.set(key, value),
    },
  });
  const list = demoAdapter.listDashboards;
  try {
    await action({ state, list });
  } finally {
    if (previous) Object.defineProperty(globalThis, "localStorage", previous);
    else delete globalThis.localStorage;
  }
}

for (const count of [0, 1, 25, 26, 121]) {
  test(`demo dashboards pagination reports correct totals for ${count} items`, async () => {
    await withDashboards(count, async ({ list }) => {
      const result = await list();
      assert.equal(result.page, 1);
      assert.equal(result.pageSize, 25);
      assert.equal(result.totalCount, count);
      assert.equal(result.totalPages, Math.max(1, Math.ceil(count / 25)));
      assert.equal(result.items.length, Math.min(count, 25));
      assert.equal(
        new Set(result.items.map((item) => item.id)).size,
        result.items.length,
      );
    });
  });
}

test(`demo dashboards pages are stable, disjoint and normalized`, async () => {
  await withDashboards(121, async ({ list, state }) => {
    const first = await list({ pageSize: 100 });
    const second = await list({ page: 2, pageSize: 100 });
    assert.equal(first.items.length, 100);
    assert.equal(second.items.length, 21);
    assert.equal(second.items[0].id, `dashboards-100`);
    assert.ok(
      first.items.every(
        (item) => !second.items.some((other) => other.id === item.id),
      ),
    );
    assert.deepEqual(await list({ pageSize: 100 }), first);
    for (const page of [0, -1, 1.5, 3, 2147483648]) {
      assert.equal((await list({ page, pageSize: 100 })).page, 1);
    }
    for (const pageSize of [0, -1, 101, 125, 1.5, NaN, Infinity]) {
      assert.equal((await list({ pageSize })).pageSize, 25);
    }
    state.dashboards[100].createdAtUtc = "2027-01-01T00:00:00Z";
    localStorage.setItem(DEMO_STORAGE_KEY, JSON.stringify(state));
    const newest = await list({ sort: "Newest" });
    assert.deepEqual(
      newest.items.slice(0, 3).map((item) => item.id),
      [`dashboards-100`, `dashboards-000`, `dashboards-001`],
    );
  });
});

test("demo filters dashboard metadata before pagination", async () => {
  await withDashboards(4, async ({ list, state }) => {
    const [unknown, current, previous, empty] = state.dashboards;
    current.lastUpdatedAtUtc = new Date(Date.now() - 3_600_000).toISOString();
    previous.lastUpdatedAtUtc = new Date(
      Date.now() - 10 * 86_400_000,
    ).toISOString();
    state.widgets = [
      { dashboardId: current.id, datasetId: "source-a" },
      { dashboardId: current.id, datasetId: null },
      { dashboardId: previous.id, datasetId: "source-b" },
      { dashboardId: unknown.id, datasetId: "source-a" },
    ].map((widget, index) => ({
      ...widget,
      id: `widget-${index}`,
      type: "Kpi",
      layout: { x: 0, y: index * 31, width: 12, height: 20 },
    }));
    localStorage.setItem(DEMO_STORAGE_KEY, JSON.stringify(state));

    const page = await list({
      content: ["ContainsWidgets"],
      datasetIds: ["SOURCE-A", "source-b"],
      updated: ["Last7Days", "Days8To30"],
      page: 2,
      pageSize: 1,
    });
    assert.equal(page.totalCount, 2);
    assert.deepEqual(
      page.items.map(({ id }) => id),
      [previous.id],
    );

    const result = await list();
    assert.deepEqual(
      result.items.map(({ id }) => id),
      [current.id, previous.id, unknown.id, empty.id],
    );
    assert.deepEqual(
      result.items.map(({ widgetCount }) => widgetCount),
      [2, 1, 1, 0],
    );
    assert.equal(result.items[2].lastUpdatedAtUtc, null);
    assert.deepEqual(
      result.items[0].thumbnailWidgets.map(({ y }) => y),
      [0, 31],
    );
    assert.deepEqual(result.items[1].thumbnailWidgets, []);
  });
});

test("off-page details remain accessible and dashboard lists do not invent a revision", async () => {
  await withDashboards(121, async ({ list }) => {
    const result = await list({ page: 2, pageSize: 100 });
    assert.ok(result.items.every((item) => !Object.hasOwn(item, "revision")));
    const detail = await demoAdapter.getDashboard("dashboards-120");
    assert.equal(detail.revision, 121);
    assert.equal(detail.name, "Item 120");
  });
});

test("demo dashboard mutations update totals and off-page resources", async () => {
  await withDashboards(26, async ({ list }) => {
    const created = await demoAdapter.createDashboard("New dashboard");
    assert.equal((await list()).totalCount, 27);
    await demoAdapter.deleteDashboard(created.id);
    assert.equal((await list()).totalCount, 26);
    await demoAdapter.deleteDashboard("dashboards-024");
    const normalized = await list({ page: 2 });
    assert.equal(normalized.page, 1);
    assert.equal(normalized.totalCount, 25);
    assert.equal(normalized.totalPages, 1);
  });
});

test("demo management duplicates only persisted widget state and keeps detail sources unique", async () => {
  await withDashboards(1, async ({ list, state }) => {
    const [original] = state.dashboards;
    const { dataset } = state.datasets[0];
    const widgets = [dataset.id, dataset.id, null].map((datasetId, index) => ({
      id: `original-${index}`,
      dashboardId: original.id,
      datasetId,
      type: "BarChart",
      title: `Chart ${index}`,
      aggregation: "Sum",
      groupByColumn: "Region",
      measureColumn: "Revenue",
      createdAtUtc: original.createdAtUtc,
      layout: { x: 0, y: index * 20, width: 12, height: 20 },
    }));
    state.widgets = widgets;
    localStorage.setItem(DEMO_STORAGE_KEY, JSON.stringify(state));
    const details = await demoAdapter.getDashboard(original.id);
    assert.deepEqual(details.datasets, [
      {
        id: dataset.id,
        name: dataset.name,
        datasetType: "Original",
        sourceFormat: "CSV",
      },
    ]);
    assert.equal(details.widgetCount, 3);

    const editorState = await demoAdapter.getDashboardEditorState(original.id);
    editorState.widgets[0].layout.y = 100;
    editorState.widgets[0].title = "Unsaved";
    const { id } = await demoAdapter.duplicateDashboard(original.id, " Copy ");
    const copied = (await demoAdapter.listWidgets(id)).sort(
      (a, b) => a.layout.y - b.layout.y,
    );
    assert.equal(copied.length, widgets.length);
    for (const [index, item] of copied.entries()) {
      assert.notEqual(item.id, widgets[index].id);
      assert.equal(item.dashboardId, id);
      assert.deepEqual(item.layout, widgets[index].layout);
      assert.equal(item.datasetId, widgets[index].datasetId);
      assert.equal(item.title, widgets[index].title);
    }

    assert.equal((await demoAdapter.getDashboard(id)).revision, 0);
    assert.deepEqual(await demoAdapter.getDashboard(original.id), details);
    await demoAdapter.renameDashboard(original.id, `  ${details.name}  `);
    assert.deepEqual(await demoAdapter.getDashboard(original.id), details);
    await demoAdapter.renameDashboard(original.id, " Renamed ");
    const renamed = await demoAdapter.getDashboard(original.id);
    assert.equal(renamed.name, "Renamed");
    assert.equal(renamed.revision, details.revision);
    assert.ok(renamed.lastUpdatedAtUtc);
    await assert.rejects(
      demoAdapter.renameDashboard(original.id, "Bad\0name"),
      /null character/,
    );
    assert.equal((await list()).totalCount, 2);
  });
});

test("API collection adapters request one page and preserve actual JSON without a list revision", async () => {
  const previous = globalThis.fetch;
  const calls = [];
  const dashboard = {
    id: "off-page-dashboard",
    name: "Dashboard",
    createdAtUtc: "2026-11-26T00:00:00Z",
  };
  const dashboardPage = {
    items: [
      {
        ...dashboard,
        lastUpdatedAtUtc: null,
        widgetCount: 2,
        thumbnailWidgets: [],
      },
    ],
    page: 2,
    pageSize: 48,
    totalCount: 49,
    totalPages: 2,
  };
  const dashboardDetails = {
    ...dashboard,
    revision: 7,
    lastUpdatedAtUtc: null,
    widgetCount: 2,
    datasets: [],
  };
  globalThis.fetch = async (url, options) => {
    calls.push(url);
    assert.equal(options.credentials, "include");
    if (options.method === "PATCH") {
      assert.deepEqual(JSON.parse(options.body), { name: "Renamed" });
      return new Response(null, { status: 204 });
    }
    if (options.method === "POST") {
      assert.deepEqual(JSON.parse(options.body), { name: "Copy" });
      return Response.json({ id: "copy-id" }, { status: 201 });
    }

    const body = url.includes("?") ? dashboardPage : dashboardDetails;
    return new Response(JSON.stringify(body), {
      status: 200,
      headers: { "Content-Type": "application/json" },
    });
  };
  try {
    const dashboards = await apiAdapter.listDashboards({
      page: 2,
      pageSize: 48,
      search: "  Sales  ",
      content: ["ContainsWidgets", "Empty"],
      datasetIds: ["d9389e56-fd60-4ad0-88ce-f552399937a1"],
      updated: ["Last7Days", "Days8To30"],
      sort: "MostWidgets",
    });
    assert.deepEqual(dashboards, dashboardPage);
    assert.equal(Object.hasOwn(dashboards.items[0], "revision"), false);
    assert.deepEqual(
      await apiAdapter.getDashboard(dashboard.id),
      dashboardDetails,
    );
    await apiAdapter.renameDashboard(dashboard.id, "Renamed");
    assert.deepEqual(
      await apiAdapter.duplicateDashboard(dashboard.id, "Copy"),
      { id: "copy-id" },
    );
    assert.equal(calls.length, 4);
    const listRequest = new URL(calls[0], "https://aperture.test");
    assert.equal(listRequest.pathname, "/api/dashboards");
    assert.deepEqual(
      [...listRequest.searchParams],
      [
        ["page", "2"],
        ["pageSize", "48"],
        ["search", "Sales"],
        ["content", "ContainsWidgets"],
        ["content", "Empty"],
        ["datasetId", "d9389e56-fd60-4ad0-88ce-f552399937a1"],
        ["updated", "Days8To30"],
        ["updated", "Last7Days"],
        ["sort", "MostWidgets"],
      ],
    );
    assert.equal(calls[1], "/api/dashboards/off-page-dashboard");
    assert.equal(calls[2], "/api/dashboards/off-page-dashboard");
    assert.equal(calls[3], "/api/dashboards/off-page-dashboard/duplicate");
  } finally {
    globalThis.fetch = previous;
  }
});
