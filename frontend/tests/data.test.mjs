import test from "node:test";
import assert from "node:assert/strict";
import { parseCsv, createSampleFile } from "../src/mocks/csv.ts";
import {
  queryRows,
  profileRows,
  transformRows,
} from "../src/mocks/analytics.ts";
import {
  readDemoState,
  mutateDemoState,
  DEMO_STORAGE_KEY,
} from "../src/mocks/store.ts";
import { createSeed } from "../src/mocks/seed.ts";
import { demoAdapter } from "../src/mocks/adapter.ts";
import { mockPreparation } from "../src/mocks/preparation.ts";

function memoryStorage() {
  const items = new Map();
  return {
    getItem: (key) => items.get(key) ?? null,
    setItem: (key, value) => items.set(key, value),
  };
}

test("CSV preserves quoted separators, escaped quotes, newlines, BOM and missing cells", () => {
  const parsed = parseCsv(
    '\uFEFFname,note,amount\r\n"A, B","Line 1\nLine ""2""",12\r\nC,,\r\n,,',
  );
  assert.deepEqual(parsed.columns, ["name", "note", "amount"]);
  assert.deepEqual(parsed.rows, [
    { name: "A, B", note: 'Line 1\nLine "2"', amount: "12" },
    { name: "C", note: null, amount: null },
    { name: null, note: null, amount: null },
  ]);
  assert.deepEqual(parseCsv("country;amount\nPoland;42").rows, [
    { country: "Poland", amount: "42" },
  ]);
});

test("CSV rejects malformed, duplicate, empty and ragged inputs", () => {
  for (const invalid of [
    "",
    "name,amount",
    "name,name\nA,B",
    ",amount\nA,2",
    'name,amount\n"A,2',
    "name,amount\nA,2,3",
    'name,amount\n"A"bad,2',
  ]) {
    assert.throws(() => parseCsv(invalid), Error, invalid);
  }
});

test("sample CSV roundtrips the real fixture rows", async () => {
  const file = createSampleFile();
  const result = parseCsv(await file.text());
  assert.deepEqual(result.rows, createSeed().datasets[0].rows);
  assert.equal(result.rows.length, 240);
});

test("queries count non-null measures, omit empty sum groups, and keep null labels last", () => {
  const columns = ["region", "amount"];
  const rows = [
    { region: "B", amount: "10" },
    { region: "B", amount: "20" },
    { region: "B", amount: null },
    { region: "A", amount: null },
    { region: null, amount: "5" },
  ];
  const base = { groupByColumn: "region", measureColumn: "amount" };
  assert.deepEqual(
    queryRows(columns, rows, { ...base, aggregation: "Count" }),
    [
      { label: "A", value: 0 },
      { label: "B", value: 2 },
      { label: null, value: 1 },
    ],
  );
  assert.deepEqual(queryRows(columns, rows, { ...base, aggregation: "Sum" }), [
    { label: "B", value: 30 },
    { label: null, value: 5 },
  ]);
  assert.equal(
    queryRows(columns, rows, { ...base, aggregation: "Average" })[0].value,
    15,
  );
  assert.equal(
    queryRows(columns, rows, { ...base, aggregation: "Min" })[0].value,
    10,
  );
  assert.equal(
    queryRows(columns, rows, { ...base, aggregation: "Max" })[0].value,
    20,
  );
  assert.throws(
    () =>
      queryRows(columns, rows, {
        ...base,
        aggregation: "Sum",
        measureColumn: "region",
      }),
    /numeric/,
  );
});

test("profiles derive completeness and numeric statistics from all rows", () => {
  const source = createSeed().datasets[0];
  const profile = profileRows(source.dataset, source.columns, source.rows);
  const region = profile.columns.find((column) => column.name === "region");
  const revenue = profile.columns.find((column) => column.name === "revenue");
  assert.equal(region.nullCount, 7);
  assert.equal(revenue.type, "number");
  assert.equal(profile.rowCount, 240);
  assert.equal(profile.previewRows.length, 10);
  assert.equal(
    Number(revenue.min),
    Math.min(...source.rows.map((row) => Number(row.revenue))),
  );
});

test("preparation is ordered and never mutates the original rows", () => {
  const original = [
    { name: " A ", region: null },
    { name: "A", region: "Europe" },
    { name: "B", region: null },
  ];
  const recipe = [
    { id: "1", kind: "trim", column: "name" },
    { id: "2", kind: "fill", column: "region", value: "Europe" },
    { id: "3", kind: "deduplicate", column: "" },
  ];
  assert.deepEqual(transformRows(["name", "region"], original, recipe), [
    { name: "A", region: "Europe" },
    { name: "B", region: "Europe" },
  ]);
  assert.equal(original[0].name, " A ");
  assert.equal(
    transformRows(["name", "region"], original, [
      { id: "4", kind: "drop-empty", column: "region" },
    ]).length,
    1,
  );
  assert.throws(
    () =>
      transformRows(["name", "region"], original, [
        { id: "5", kind: "trim", column: "missing" },
      ]),
    /not in this dataset/,
  );
});

test("demo mutations persist across reads and failed writes retain the old state", () => {
  const storage = memoryStorage();
  mutateDemoState((state) => {
    state.dashboards[0].name = "Saved dashboard";
  }, storage);
  assert.equal(readDemoState(storage).dashboards[0].name, "Saved dashboard");
  const before = storage.getItem(DEMO_STORAGE_KEY);
  const fullStorage = {
    ...storage,
    setItem: () => {
      throw new Error("Quota exceeded");
    },
  };
  assert.throws(
    () =>
      mutateDemoState((state) => {
        state.dashboards[0].name = "Unsaved dashboard";
      }, fullStorage),
    /previous workspace is unchanged/,
  );
  assert.equal(storage.getItem(DEMO_STORAGE_KEY), before);
  assert.equal(readDemoState(storage).dashboards[0].name, "Saved dashboard");
});

test("the new demo storage format ignores legacy data and leaves other keys intact", () => {
  const storage = memoryStorage();
  storage.setItem("aperture.demo.v1", "{legacy data}");
  storage.setItem("aperture:api:owner:editor", "saved draft");
  mutateDemoState((state) => {
    state.dashboards[0].name = "Updated demo";
  }, storage);
  assert.equal(readDemoState(storage).dashboards[0].name, "Updated demo");
  assert.equal(readDemoState(storage).version, 2);
  assert.equal(storage.getItem("aperture.demo.v1"), "{legacy data}");
  assert.equal(storage.getItem("aperture:api:owner:editor"), "saved draft");
});

test("corrupt persisted data is reported without silently replacing user work", () => {
  const storage = memoryStorage();
  storage.setItem(DEMO_STORAGE_KEY, "{corrupt");
  assert.throws(() => readDemoState(storage), /could not be read/);
  assert.equal(storage.getItem(DEMO_STORAGE_KEY), "{corrupt");
});

test("demo uses stored source formats in dataset and dashboard responses", async () => {
  const storage = memoryStorage();
  const state = createSeed();
  const [csv, tsv] = state.datasets;
  assert.equal(csv.sourceFormat, "CSV");
  assert.equal(tsv.sourceFormat, "TSV");
  delete csv.sourceFormat;
  const unknown = {
    ...csv,
    sourceFormat: null,
    dataset: { ...csv.dataset, id: "unknown" },
  };
  state.datasets.push(unknown);
  for (const item of [tsv, unknown]) {
    const datasetId = item.dataset.id;
    state.widgets.push({
      ...state.widgets[0],
      id: `widget-${datasetId}`,
      datasetId,
    });
  }
  storage.setItem(DEMO_STORAGE_KEY, JSON.stringify(state));
  const previous = Object.getOwnPropertyDescriptor(globalThis, "localStorage");
  Object.defineProperty(globalThis, "localStorage", {
    configurable: true,
    value: storage,
  });
  try {
    const expected = {
      [csv.dataset.id]: "CSV",
      [tsv.dataset.id]: "TSV",
      unknown: null,
    };
    const list = await demoAdapter.listDatasets();
    assert.deepEqual(
      Object.fromEntries(
        list.items.map(({ id, sourceFormat }) => [id, sourceFormat]),
      ),
      expected,
    );
    const dashboard = await demoAdapter.getDashboard(state.dashboards[0].id);
    assert.deepEqual(
      Object.fromEntries(
        dashboard.datasets.map(({ id, sourceFormat }) => [id, sourceFormat]),
      ),
      expected,
    );
    const imports = demoAdapter.importSessions;
    const upload = await imports.upload(
      new File(['a\tb\n1\t""\n2\t'], "source.tsv"),
    );
    const preview = await imports.preview(upload.id, upload.revision, null);
    assert.deepEqual(preview.rows, [
      ["1", ""],
      ["2", null],
    ]);
    await assert.rejects(
      imports.confirm(upload.id, preview.revision, "Test"),
      /Validate/,
    );
    const validated = await imports.validate(upload.id, preview.revision, [
      "VARCHAR",
      "VARCHAR",
    ]);
    await assert.rejects(
      imports.confirm(upload.id, preview.revision, "Test"),
      /changed/,
    );
    await imports.cancel(upload.id);
    await assert.rejects(
      imports.confirm(upload.id, validated.revision, "Test"),
      /expired/,
    );
    assert.equal(
      (await demoAdapter.listDatasets()).totalCount,
      list.totalCount,
    );
  } finally {
    if (previous) Object.defineProperty(globalThis, "localStorage", previous);
    else delete globalThis.localStorage;
  }
});

test("a complete local journey persists imports, prepared datasets, dashboards and chart queries", async () => {
  const previous = Object.getOwnPropertyDescriptor(globalThis, "localStorage");
  Object.defineProperty(globalThis, "localStorage", {
    configurable: true,
    value: memoryStorage(),
  });
  try {
    const imports = demoAdapter.importSessions;
    const upload = await imports.upload(createSampleFile());
    const preview = await imports.preview(upload.id, upload.revision, null);
    const validated = await imports.validate(
      upload.id,
      preview.revision,
      preview.columns.map((c) => c.importType),
    );
    const imported = await imports.confirm(
      upload.id,
      validated.revision,
      "retail_sales_sample",
    );
    const profile = await demoAdapter.getProfile(imported.datasetId);
    assert.equal(profile.rowCount, 240);
    const steps = [
      {
        id: "fill-regions",
        kind: "fill",
        column: "region",
        value: "Unassigned",
      },
    ];
    mockPreparation.saveRecipe(imported.datasetId, steps);
    assert.deepEqual(mockPreparation.getRecipe(imported.datasetId), steps);
    const prepared = await mockPreparation.applyRecipe(
      imported.datasetId,
      steps,
    );
    assert.notEqual(prepared.id, imported.datasetId);
    assert.equal(
      (await demoAdapter.getProfile(prepared.id)).columns.find(
        (column) => column.name === "region",
      ).nullCount,
      0,
    );
    assert.equal(
      (await demoAdapter.getProfile(imported.datasetId)).columns.find(
        (column) => column.name === "region",
      ).nullCount,
      7,
    );
    const dashboard = await demoAdapter.createDashboard("A new perspective");
    const snapshot = await demoAdapter.getDashboardEditorState(dashboard.id);

    const widgetId = crypto.randomUUID();

    await demoAdapter.updateDashboardWidgets(
      dashboard.id,
      [
        ...snapshot.widgets.map((item) => ({
          widgetId: item.id,
          datasetId: item.datasetId,
          type: item.type,
          title: item.title,
          groupByColumn: item.groupByColumn,
          measureColumn: item.measureColumn,
          aggregation: item.aggregation,
          layout: item.layout,
        })),
        {
          widgetId,
          datasetId: prepared.id,
          type: "BarChart",
          title: "Revenue by region",
          groupByColumn: "region",
          measureColumn: "revenue",
          aggregation: "Sum",
          layout: { x: 0, y: 0, width: 6, height: 14 },
        },
      ],
      snapshot.dashboard.revision,
    );

    const widget = (await demoAdapter.listWidgets(dashboard.id)).find(
      (item) => item.id === widgetId,
    );

    assert.ok(widget);
    const chartData = await demoAdapter.widgetData(dashboard.id, widget.id);
    assert.ok(
      chartData.some((item) => item.label === "Unassigned" && item.value > 0),
    );
    assert.equal(
      (await demoAdapter.listWidgets(dashboard.id))[0].id,
      widget.id,
    );
    assert.equal((await demoAdapter.getDataset(prepared.id)).id, prepared.id);
    const dashboardBefore = await demoAdapter.getDashboard(dashboard.id);

    const widgetBefore = (await demoAdapter.listWidgets(dashboard.id)).find(
      (item) => item.id === widget.id,
    );

    assert.ok(widgetBefore);

    await demoAdapter.deleteDataset(prepared.id);

    await assert.rejects(demoAdapter.getDataset(prepared.id), /not found/);

    assert.equal((await demoAdapter.listDatasets()).totalCount, 3);

    const dashboardAfter = await demoAdapter.getDashboard(dashboard.id);

    assert.equal(dashboardAfter.revision, dashboardBefore.revision + 1);

    const widgetsAfter = await demoAdapter.listWidgets(dashboard.id);

    assert.equal(widgetsAfter.length, 1);

    const detachedWidget = widgetsAfter[0];

    assert.equal(detachedWidget.id, widget.id);
    assert.equal(detachedWidget.dashboardId, dashboard.id);
    assert.equal(detachedWidget.datasetId, null);

    assert.equal(detachedWidget.title, widgetBefore.title);
    assert.equal(detachedWidget.type, widgetBefore.type);
    assert.equal(detachedWidget.groupByColumn, widgetBefore.groupByColumn);
    assert.equal(detachedWidget.measureColumn, widgetBefore.measureColumn);
    assert.equal(detachedWidget.aggregation, widgetBefore.aggregation);
    assert.deepEqual(detachedWidget.layout, widgetBefore.layout);

    await assert.rejects(
      demoAdapter.widgetData(dashboard.id, widget.id),
      /source dataset is unavailable/,
    );

    const beforeRemoval = await demoAdapter.getDashboardEditorState(
      dashboard.id,
    );

    await demoAdapter.updateDashboardWidgets(
      dashboard.id,
      beforeRemoval.widgets
        .filter((item) => item.id !== widget.id)
        .map((item) => ({
          widgetId: item.id,
          datasetId: item.datasetId,
          type: item.type,
          title: item.title,
          groupByColumn: item.groupByColumn,
          measureColumn: item.measureColumn,
          aggregation: item.aggregation,
          layout: item.layout,
        })),
      beforeRemoval.dashboard.revision,
    );

    assert.equal((await demoAdapter.listWidgets(dashboard.id)).length, 0);
    await demoAdapter.deleteDashboard(dashboard.id);
    await assert.rejects(demoAdapter.getDashboard(dashboard.id), /not found/);
  } finally {
    if (previous) Object.defineProperty(globalThis, "localStorage", previous);
    else delete globalThis.localStorage;
  }
});

test("decimal results retain all digits for sorting, display and KPI totals", async () => {
  const { compareNumbers, displayValue, sumValues } =
    await import("../src/data/exactNumbers.ts");
  const items = [
    {
      label: "A",
      value: 1e38,
      exactValue: "99999999999999999999999999999999999999",
    },
    {
      label: "B",
      value: -1e38,
      exactValue: "-99999999999999999999999999999999999998",
    },
    { label: "C", value: 0.01, exactValue: ".01" },
  ];
  assert.equal(compareNumbers("9007199254740993", "9007199254740992"), 1);
  assert.equal(compareNumbers("-.00001", "-.00002"), 1);
  assert.equal(sumValues(items).exactValue, "1.01");
  assert.equal(displayValue(items[0], String), items[0].exactValue);
  assert.equal(
    displayValue({ value: 0.33, isApproximate: true }, String),
    "≈ 0.33",
  );
});

test("decimal parameters gate validation and fragment edits invalidate record positions", async () => {
  const { updateRepairs, validColumnType } =
    await import("../src/data/importSessions.ts");
  for (const type of [
    "DECIMAL(38,38)",
    "DECIMAL(1,0)",
    "DECIMAL(10,2)",
    "DOUBLE",
  ]) {
    assert.equal(validColumnType(type), true);
  }
  for (const type of [
    "DECIMAL",
    "DECIMAL(,2)",
    "DECIMAL(10,)",
    "DECIMAL(0,0)",
    "DECIMAL(39,0)",
    "DECIMAL(10,11)",
  ]) {
    assert.equal(validColumnType(type), false);
  }
  const first = { id: "a", offset: 1, originalText: "x", replacement: "y" };
  const second = { id: "b", offset: 8, originalText: "z", replacement: "" };
  const previous = {
    manualCorrections: [{ recordNumber: 5, skip: true, replacement: null }],
    fragmentCorrections: [first],
  };
  for (const fragmentCorrections of [
    [first, second],
    [{ ...first, replacement: "\n" }],
    [],
  ]) {
    const updated = updateRepairs(previous, {
      ...previous,
      fragmentCorrections,
    });
    assert.deepEqual(updated.manualCorrections, []);
    assert.deepEqual(updated.fragmentCorrections, fragmentCorrections);
  }
  assert.equal(
    updateRepairs(previous, { ...previous }).manualCorrections,
    previous.manualCorrections,
  );
});
