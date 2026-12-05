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

for (const count of [0, 1, 24, 25, 121]) {
  test(`demo dataset pagination reports exact totals for ${count} datasets`, async () => {
    await withDatasets(count, async () => {
      const page = await demoAdapter.listDatasets();
      assert.equal(page.page, 1);
      assert.equal(page.pageSize, 24);
      assert.equal(page.totalCount, count);
      assert.equal(page.totalPages, Math.max(1, Math.ceil(count / 24)));
      assert.equal(page.items.length, Math.min(count, 24));
      assert.equal(
        new Set(page.items.map((item) => item.id)).size,
        page.items.length,
      );
    });
  });
}

test("demo pages are disjoint, deterministic, and selected details remain available off-page", async () => {
  await withDatasets(25, async () => {
    const first = await demoAdapter.listDatasets();
    const second = await demoAdapter.listDatasets({ page: 2 });
    assert.equal(second.page, 2);
    assert.equal(second.items.length, 1);
    assert.equal(second.items[0].id, "dataset-024");
    assert.ok(first.items.every((item) => item.id !== second.items[0].id));
    assert.deepEqual(await demoAdapter.listDatasets(), first);
    assert.deepEqual(
      await demoAdapter.getDataset(second.items[0].id),
      second.items[0],
    );
    await assert.rejects(
      demoAdapter.getDataset("missing-dataset"),
      /not found/,
    );
  });
});

test("normalization matches collection defaults and limits without changing valid sizes", async () => {
  assert.deepEqual(normalizePagination(), { page: 1, pageSize: 24 });
  for (const value of [0, -1, 97, 100, 1.5, NaN, Infinity]) {
    assert.equal(normalizePagination({ pageSize: value }).pageSize, 24);
  }
  for (const value of [1, 4, 24, 48, 96]) {
    assert.equal(normalizePagination({ pageSize: value }).pageSize, value);
  }
  for (const value of [0, -1, 1.5, NaN, Infinity, 2_147_483_648]) {
    assert.equal(normalizePagination({ page: value }).page, 1);
  }
  await withDatasets(121, async () => {
    const normalized = await demoAdapter.listDatasets({
      page: -2,
      pageSize: 100,
    });
    assert.equal(normalized.page, 1);
    assert.equal(normalized.pageSize, 24);
    assert.equal(normalized.totalPages, 6);
    const last = await demoAdapter.listDatasets({
      page: 2,
      pageSize: 96,
    });
    assert.equal(last.items.length, 25);
    assert.equal(last.totalPages, 2);
    const outOfRange = await demoAdapter.listDatasets({
      page: 3,
      pageSize: 96,
    });
    assert.equal(outOfRange.page, 1);
    assert.equal(outOfRange.items.length, 96);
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
    pageSize: 24,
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
      await apiAdapter.listDatasets({ page: 99, pageSize: 100 }),
      page,
    );
    assert.deepEqual(await apiAdapter.getDataset(selected.id), selected);
    assert.deepEqual(calls, [
      "/api/datasets?page=99&pageSize=24",
      "/api/datasets/off-page",
    ]);
  } finally {
    globalThis.fetch = previous;
  }
});

test("page cache entries remain distinct and list invalidation reaches every page", async () => {
  const client = new QueryClient();
  try {
    const keys = [
      queryKeys.datasets.page("api:owner:1", 1, 24),
      queryKeys.datasets.page("api:owner:1", 2, 24),
      queryKeys.datasets.page("api:owner:1", 1, 96),
      queryKeys.datasets.page("api:owner:1", 1, 24, "sales", false),
      queryKeys.datasets.page("api:owner:1", 1, 24, "sales", true),
      queryKeys.datasets.page("api:owner:1", 1, 24, "revenue", true),
      queryKeys.datasets.summary("api:owner:1"),
    ];
    for (const [index, key] of keys.entries())
      client.setQueryData(key, { index });
    const otherKey = queryKeys.datasets.page("api:other:1", 1, 24);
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
    pageSize: 24,
    search: "",
    readyOnly: false,
  });
  assert.deepEqual(
    normalizeDatasetListParams({
      page: 2,
      pageSize: 48,
      search: "  Łódź  ",
      readyOnly: true,
    }),
    { page: 2, pageSize: 48, search: "Łódź", readyOnly: true },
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
      if (index >= 10) item.dataset.name = `Raport ŁÓDŹ ${index} 100%_`;
      if (index % 2 === 1) item.dataset.currentVersion = null;
    });
    localStorage.setItem(DEMO_STORAGE_KEY, JSON.stringify(state));

    const filtered = await demoAdapter.listDatasets({
      search: "raport łódź",
      readyOnly: true,
    });
    assert.equal(filtered.totalCount, 25);
    assert.equal(filtered.totalPages, 2);
    assert.equal(filtered.items.length, 24);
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

    const includingPending = await demoAdapter.listDatasets({
      search: "100%_",
    });
    assert.equal(includingPending.totalCount, 50);
    assert.equal(includingPending.totalPages, 3);
    assert.equal(
      (await demoAdapter.listDatasets({ search: "missing%_" })).totalCount,
      0,
    );
  });
});

test("account summary includes off-page ready rows and ignores list filters", async () => {
  await withDatasets(25, async (state) => {
    state.datasets.forEach((item, index) => {
      item.dataset.currentVersion =
        index === 0 || index === 24
          ? {
              ...item.dataset.currentVersion,
              rowCount: index === 0 ? 0 : 850000,
            }
          : null;
    });
    localStorage.setItem(DEMO_STORAGE_KEY, JSON.stringify(state));
    const expected = { totalCount: 25, readyCount: 2, totalRows: 850000 };
    assert.deepEqual(await demoAdapter.getDatasetsSummary(), expected);

    await demoAdapter.listDatasets({ page: 2 });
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
