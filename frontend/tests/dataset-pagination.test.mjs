import test from "node:test";
import assert from "node:assert/strict";
import { QueryClient } from "@tanstack/react-query";
import { createApiAdapter } from "../src/data/api.ts";
import {
  normalizeDatasetListParams,
  normalizePagination,
} from "../src/data/pagination.ts";
import { queryKeys } from "../src/data/queryKeys.ts";
import { demoAdapter } from "../src/mocks/adapter.ts";
import { createSeed } from "../src/mocks/seed.ts";
import { DEMO_STORAGE_KEY } from "../src/mocks/store.ts";

const apiAdapter = createApiAdapter();

async function withDatasets(count, action) {
  const state = createSeed();
  const source = state.datasets[0];
  state.datasets = Array.from({ length: count }, (_, index) => ({
    ...source,
    dataset: {
      ...source.dataset,
      id: `dataset-${String(index).padStart(3, "0")}`,
      name: `Dataset ${index}`,
      createdAtUtc: "2026-11-24T00:00:00Z",
    },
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
  try {
    await action(state);
  } finally {
    if (previous) Object.defineProperty(globalThis, "localStorage", previous);
    else delete globalThis.localStorage;
  }
}

for (const count of [0, 1, 25, 26, 121]) {
  test(`demo dataset pagination reports exact totals for ${count} datasets`, async () => {
    await withDatasets(count, async () => {
      const page = await demoAdapter.listDatasets();
      assert.equal(page.page, 1);
      assert.equal(page.pageSize, 25);
      assert.equal(page.totalCount, count);
      assert.equal(page.totalPages, Math.max(1, Math.ceil(count / 25)));
      assert.equal(page.items.length, Math.min(count, 25));
      assert.equal(
        new Set(page.items.map((item) => item.id)).size,
        page.items.length,
      );
    });
  });
}

test("demo pages are disjoint, deterministic, and selected details remain available off-page", async () => {
  await withDatasets(26, async () => {
    const first = await demoAdapter.listDatasets();
    const second = await demoAdapter.listDatasets({ page: 2 });
    assert.equal(second.page, 2);
    assert.equal(second.items.length, 1);
    assert.equal(second.items[0].id, "dataset-025");
    assert.ok(first.items.every((item) => item.id !== second.items[0].id));
    assert.deepEqual(await demoAdapter.listDatasets(), first);
    const detail = await demoAdapter.getDataset(second.items[0].id);
    assert.equal(detail.lastUpdatedAtUtc, null);
    assert.equal(detail.currentVersion.sourceFileSizeBytes, null);
    assert.equal(detail.currentVersion.parquetFileSizeBytes, null);
    assert.deepEqual(second.items[0], {
      id: detail.id,
      name: detail.name,
      createdAtUtc: detail.createdAtUtc,
      currentVersion: {
        id: detail.currentVersion.id,
        versionNumber: detail.currentVersion.versionNumber,
        originalFileName: detail.currentVersion.originalFileName,
        rowCount: detail.currentVersion.rowCount,
        columnCount: detail.currentVersion.columnCount,
      },
      sourceFormat: "CSV",
      datasetType: "Original",
      status: "Ready",
      latestImportStatus: null,
      qualityIssueCount: 1,
    });
    await assert.rejects(
      demoAdapter.getDataset("missing-dataset"),
      /not found/,
    );
  });
});

test("demo uses stored dashboard links and preserves metadata after a no-op rename", async () => {
  await withDatasets(0, async () => {
    const file = new File(["Product,Price\nŻur,12"], "food.csv");
    const { datasetId } = await demoAdapter.importCsv(file);
    const created = await demoAdapter.getDataset(datasetId);
    assert.equal(created.currentVersion.sourceFileSizeBytes, file.size);
    assert.equal(created.currentVersion.parquetFileSizeBytes, null);
    assert.equal(created.lastUpdatedAtUtc, created.createdAtUtc);

    const state = JSON.parse(localStorage.getItem(DEMO_STORAGE_KEY));
    const dashboard = state.dashboards[0];
    const linked = {
      ...state.widgets[0],
      datasetId,
      dashboardId: dashboard.id,
    };
    state.widgets = [linked, { ...linked, id: "another-widget" }];
    localStorage.setItem(DEMO_STORAGE_KEY, JSON.stringify(state));
    assert.deepEqual(await demoAdapter.getDatasetUsage(datasetId), [
      { id: dashboard.id, name: dashboard.name },
    ]);

    await demoAdapter.renameDataset(datasetId, "  New name  ");
    const renamed = await demoAdapter.getDataset(datasetId);
    assert.equal(renamed.name, "New name");
    assert.deepEqual(renamed.currentVersion, created.currentVersion);
    await demoAdapter.renameDataset(datasetId, " New name ");
    assert.equal(
      (await demoAdapter.getDataset(datasetId)).lastUpdatedAtUtc,
      renamed.lastUpdatedAtUtc,
    );
  });
});

test("dataset type tabs filter demo rows before slicing pages", async () => {
  await withDatasets(28, async (state) => {
    state.datasets[26].datasetType = "Prepared";
    state.datasets[27].datasetType = "Prepared";
    localStorage.setItem(DEMO_STORAGE_KEY, JSON.stringify(state));
    const prepared = await demoAdapter.listDatasets({
      datasetType: "Prepared",
      pageSize: 1,
    });
    assert.equal(prepared.totalCount, 2);
    assert.equal(prepared.totalPages, 2);
    assert.equal(prepared.items[0].id, "dataset-026");
    const second = await demoAdapter.listDatasets({
      datasetType: "Prepared",
      pageSize: 1,
      page: 2,
    });
    assert.equal(second.items[0].id, "dataset-027");
    const original = await demoAdapter.listDatasets({
      datasetType: "Original",
    });
    assert.equal(original.totalCount, 26);
  });
});

test("normalization matches collection defaults and limits without changing valid sizes", async () => {
  assert.deepEqual(normalizePagination(), { page: 1, pageSize: 25 });
  for (const value of [0, -1, 101, 125, 1.5, NaN, Infinity]) {
    assert.equal(normalizePagination({ pageSize: value }).pageSize, 25);
  }
  for (const value of [1, 4, 10, 25, 50, 100]) {
    assert.equal(normalizePagination({ pageSize: value }).pageSize, value);
  }
  for (const value of [0, -1, 1.5, NaN, Infinity, 2_147_483_648]) {
    assert.equal(normalizePagination({ page: value }).page, 1);
  }
  await withDatasets(121, async () => {
    const normalized = await demoAdapter.listDatasets({
      page: -2,
      pageSize: 101,
    });
    assert.equal(normalized.page, 1);
    assert.equal(normalized.pageSize, 25);
    assert.equal(normalized.totalPages, 5);
    const last = await demoAdapter.listDatasets({
      page: 2,
      pageSize: 100,
    });
    assert.equal(last.items.length, 21);
    assert.equal(last.totalPages, 2);
    const outOfRange = await demoAdapter.listDatasets({
      page: 3,
      pageSize: 100,
    });
    assert.equal(outOfRange.page, 1);
    assert.equal(outOfRange.items.length, 100);
  });
});

test("API requests one dataset page and preserves server normalization and off-page details", async () => {
  const previous = globalThis.fetch;
  const calls = [];
  const selected = {
    id: "off-page",
    name: "Selected source",
    currentVersion: { id: "version" },
  };
  const page = {
    items: [],
    page: 1,
    pageSize: 25,
    totalCount: 25,
    totalPages: 2,
  };
  globalThis.fetch = async (url) => {
    calls.push(url);
    return new Response(
      JSON.stringify(url.endsWith("/off-page") ? selected : page),
      {
        status: 200,
        headers: { "Content-Type": "application/json" },
      },
    );
  };
  try {
    assert.deepEqual(
      await apiAdapter.listDatasets({
        page: 99,
        pageSize: 101,
        statuses: ["Ready", "Pending", "Ready"],
        quality: ["NoIssues", "HasIssues"],
        sort: "MostIssues",
      }),
      page,
    );
    assert.deepEqual(await apiAdapter.getDataset(selected.id), selected);
    assert.deepEqual(calls, [
      "/api/datasets?page=99&pageSize=25&status=Pending&status=Ready&quality=HasIssues&quality=NoIssues&sort=MostIssues",
      "/api/datasets/off-page",
    ]);
  } finally {
    globalThis.fetch = previous;
  }
});

test("API sends a JSON rename and reads dataset usage from its own endpoint", async () => {
  const previous = globalThis.fetch;
  const calls = [];
  const usage = [{ id: "dashboard", name: "Sales" }];

  globalThis.fetch = async (url, options) => {
    calls.push([url, options.method, options.body]);
    return options.method === "PATCH"
      ? new Response(null, { status: 204 })
      : Response.json(usage);
  };
  try {
    await apiAdapter.renameDataset("dataset", "New name");
    assert.deepEqual(await apiAdapter.getDatasetUsage("dataset"), usage);
    assert.deepEqual(calls, [
      ["/api/datasets/dataset", "PATCH", JSON.stringify({ name: "New name" })],
      ["/api/datasets/dataset/usage", undefined, undefined],
    ]);
  } finally {
    globalThis.fetch = previous;
  }
});

test("page cache entries remain distinct and list invalidation reaches every page", async () => {
  const client = new QueryClient();
  try {
    const keys = [
      queryKeys.datasets.page("api:owner:1", 1, 25),
      queryKeys.datasets.page("api:owner:1", 2, 25),
      queryKeys.datasets.page("api:owner:1", 1, 100),
      queryKeys.datasets.page("api:owner:1", 1, 25, "sales", false),
      queryKeys.datasets.page("api:owner:1", 1, 25, "sales", true),
      queryKeys.datasets.page("api:owner:1", 1, 25, "revenue", true),
      queryKeys.datasets.page("api:owner:1", 1, 25, "sales", true, ["Ready"]),
      queryKeys.datasets.page(
        "api:owner:1",
        1,
        25,
        "sales",
        true,
        ["Ready"],
        "MostRows",
      ),
      queryKeys.datasets.summary("api:owner:1"),
    ];
    for (const [index, key] of keys.entries())
      client.setQueryData(key, { index });
    const otherKey = queryKeys.datasets.page("api:other:1", 1, 25);
    const detailKey = queryKeys.datasets.detail("api:owner:1", "off-page");
    client.setQueryData(otherKey, {});
    client.setQueryData(detailKey, {});
    for (const [index, key] of keys.entries())
      assert.equal(client.getQueryData(key).index, index);
    await client.invalidateQueries({
      queryKey: queryKeys.datasets.list("api:owner:1"),
      refetchType: "none",
    });
    for (const key of keys)
      assert.equal(client.getQueryState(key).isInvalidated, true);
    assert.equal(client.getQueryState(otherKey).isInvalidated, false);
    assert.equal(client.getQueryState(detailKey).isInvalidated, false);
  } finally {
    client.clear();
  }
});

test("dataset filter normalization trims search and keeps the ready flag", () => {
  assert.deepEqual(normalizeDatasetListParams(), {
    page: 1,
    pageSize: 25,
    datasetType: "All",
    search: "",
    readyOnly: false,
    statuses: [],
    quality: [],
    sort: "Newest",
  });
  assert.deepEqual(
    normalizeDatasetListParams({
      page: 2,
      pageSize: 48,
      search: "  Łódź  ",
      readyOnly: true,
      statuses: ["Ready", "Pending", "Ready"],
      quality: ["NoIssues", "HasIssues", "NoIssues"],
      sort: "MostRows",
    }),
    {
      page: 2,
      pageSize: 48,
      search: "Łódź",
      readyOnly: true,
      datasetType: "All",
      statuses: ["Pending", "Ready"],
      quality: ["HasIssues", "NoIssues"],
      sort: "MostRows",
    },
  );
  assert.equal(normalizeDatasetListParams({ search: "   " }).search, "");
});

test("demo search finds an off-page dataset and empty results normalize to page one", async () => {
  await withDatasets(60, async () => {
    const first = await demoAdapter.listDatasets();
    assert.ok(first.items.every((item) => item.id !== "dataset-049"));

    const found = await demoAdapter.listDatasets({
      search: "  DATASET 49  ",
    });
    assert.deepEqual(
      found.items.map((item) => item.id),
      ["dataset-049"],
    );
    assert.equal(found.totalCount, 1);
    assert.equal(found.totalPages, 1);

    const empty = await demoAdapter.listDatasets({
      page: 3,
      search: "absent",
    });
    assert.deepEqual(empty.items, []);
    assert.equal(empty.totalCount, 0);
    assert.equal(empty.totalPages, 1);
    assert.equal(empty.page, 1);
  });
});

test("demo applies combined Unicode search and readiness before counting and paging", async () => {
  await withDatasets(60, async (state) => {
    state.datasets.forEach((item, index) => {
      if (index >= 8) item.dataset.name = `Raport ŁÓDŹ ${index} 100%_`;
      if (index % 2 === 1) item.dataset.currentVersion = null;
    });
    localStorage.setItem(DEMO_STORAGE_KEY, JSON.stringify(state));

    const filtered = await demoAdapter.listDatasets({
      search: "raport łódź",
      readyOnly: true,
    });
    assert.equal(filtered.totalCount, 26);
    assert.equal(filtered.totalPages, 2);
    assert.equal(filtered.items.length, 25);
    assert.ok(filtered.items.every((item) => item.currentVersion !== null));

    const last = await demoAdapter.listDatasets({
      page: 2,
      search: "raport łódź",
      readyOnly: true,
    });
    assert.deepEqual(
      last.items.map((item) => item.id),
      ["dataset-058"],
    );
    const reset = await demoAdapter.listDatasets({
      page: 3,
      search: "raport łódź",
      readyOnly: true,
    });
    assert.equal(reset.page, 1);
    assert.deepEqual(reset.items, filtered.items);

    const includingUnknown = await demoAdapter.listDatasets({
      search: "100%_",
    });
    assert.equal(includingUnknown.totalCount, 52);
    assert.equal(includingUnknown.totalPages, 3);

    const unknown = await demoAdapter.listDatasets({
      search: "100%_",
      statuses: ["Unknown", "Failed"],
      sort: "NameDescending",
      pageSize: 1,
    });
    assert.equal(unknown.totalCount, 26);
    assert.equal(unknown.items[0].id, "dataset-009");
    assert.equal(unknown.items[0].status, "Unknown");
    assert.equal(
      (await demoAdapter.listDatasets({ search: "missing%_" })).totalCount,
      0,
    );
  });
});

test("demo counts missing columns and filters and sorts quality before paging", async () => {
  await withDatasets(4, async (state) => {
    for (const item of state.datasets) {
      item.columns = ["Product", "Amount"];
      item.rows = [
        { Product: "A", Amount: "1" },
        { Product: "B", Amount: "2" },
      ];
    }

    state.datasets[0].rows = [
      { Product: "A", Amount: null },
      { Product: "B", Amount: null },
    ];
    state.datasets[2].rows = [
      { Product: null, Amount: null },
      { Product: null, Amount: null },
    ];
    state.datasets[3].dataset.currentVersion = null;
    localStorage.setItem(DEMO_STORAGE_KEY, JSON.stringify(state));

    const page = await demoAdapter.listDatasets({
      page: 2,
      pageSize: 1,
      quality: ["HasIssues", "NoIssues"],
      sort: "MostIssues",
    });
    assert.equal(page.totalCount, 3);
    assert.deepEqual(
      page.items.map(({ id, qualityIssueCount }) => [id, qualityIssueCount]),
      [["dataset-000", 1]],
    );
    const clean = await demoAdapter.listDatasets({ quality: ["NoIssues"] });
    assert.deepEqual(
      clean.items.map(({ id, qualityIssueCount }) => [id, qualityIssueCount]),
      [["dataset-001", 0]],
    );
    const notAssessed = await demoAdapter.listDatasets({
      quality: ["NotAssessed"],
    });
    assert.equal(notAssessed.totalCount, 0);
  });
});

test("account summary includes off-page ready rows and ignores list filters", async () => {
  await withDatasets(26, async (state) => {
    state.datasets.forEach((item, index) => {
      item.dataset.currentVersion =
        index === 0 || index === 25
          ? {
              ...item.dataset.currentVersion,
              rowCount: index === 0 ? 0 : 850000,
            }
          : null;
    });
    localStorage.setItem(DEMO_STORAGE_KEY, JSON.stringify(state));
    const expected = { totalCount: 26, readyCount: 2, totalRows: 850000 };
    assert.deepEqual(await demoAdapter.getDatasetsSummary(), expected);

    const secondPage = await demoAdapter.listDatasets({ page: 2 });
    assert.equal(secondPage.items[0].currentVersion.rowCount, 850000);
    await demoAdapter.listDatasets({
      search: "absent",
      readyOnly: true,
    });
    assert.deepEqual(await demoAdapter.getDatasetsSummary(), expected);
  });
});

test("demo summary reflects import and deletion without loading every page", async () => {
  await withDatasets(0, async () => {
    const empty = { totalCount: 0, readyCount: 0, totalRows: 0 };
    assert.deepEqual(await demoAdapter.getDatasetsSummary(), empty);
    const file = new File(["region,amount\nEurope,12\nAsia,15"], "sales.csv", {
      type: "text/csv",
    });

    const imported = await demoAdapter.importCsv(file);
    assert.deepEqual(await demoAdapter.getDatasetsSummary(), {
      totalCount: 1,
      readyCount: 1,
      totalRows: 2,
    });
    await demoAdapter.deleteDataset(imported.datasetId);
    assert.deepEqual(await demoAdapter.getDatasetsSummary(), empty);
  });
});

test("API sends combined encoded filters and requests the global summary directly", async () => {
  const previous = globalThis.fetch;
  const calls = [];
  const summary = { totalCount: 125, readyCount: 110, totalRows: 850000 };
  const page = {
    items: [],
    page: 2,
    pageSize: 48,
    totalCount: 55,
    totalPages: 2,
  };
  globalThis.fetch = async (url, options) => {
    calls.push(url);
    assert.equal(options.credentials, "include");
    return new Response(
      JSON.stringify(url.endsWith("/summary") ? summary : page),
      {
        status: 200,
        headers: { "Content-Type": "application/json" },
      },
    );
  };
  try {
    assert.deepEqual(
      await apiAdapter.listDatasets({
        page: 2,
        pageSize: 48,
        search: "  Łódź & 100%_  ",
        readyOnly: true,
      }),
      page,
    );
    const requested = new URL(calls[0], "https://aperture.test");
    assert.equal(requested.pathname, "/api/datasets");
    assert.deepEqual(Object.fromEntries(requested.searchParams), {
      page: "2",
      pageSize: "48",
      search: "Łódź & 100%_",
      readyOnly: "true",
    });
    assert.deepEqual(
      await apiAdapter.getDatasetsSummary("api:owner:1"),
      summary,
    );
    assert.equal(calls.length, 2);
    assert.equal(calls[1], "/api/datasets/summary");
  } finally {
    globalThis.fetch = previous;
  }
});
