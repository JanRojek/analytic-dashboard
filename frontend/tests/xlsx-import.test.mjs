import { createApiAdapter } from "../src/data/api.ts";
import test from "node:test";
import assert from "node:assert/strict";
import { address, parseAddress, parseRange } from "../src/data/xlsxImport.ts";

test("workbook requests preserve revisions, coordinates, NULL and empty text", async (t) => {
  const calls = [];
  t.mock.method(globalThis, "fetch", async (url, options) => {
    calls.push({ url, options });
    return Response.json({});
  });
  const sessions = createApiAdapter().importSessions;
  await sessions.upload(new File(["sample"], "Report.XLSX"));
  const workbook = sessions.workbook;
  await workbook.sheets("session");
  await workbook.range("session", "A & B");
  const config = {
    sheetName: "A & B",
    range: parseRange("B2:C4"),
    hasHeader: true,
  };
  await workbook.preview("session", 2, config, ["Amount", "Note"]);
  const corrections = [
    { row: 3, column: 3, replacement: "" },
    { row: 4, column: 3, replacement: null },
  ];
  await workbook.validate(
    "session",
    3,
    ["DECIMAL(38,2)", "VARCHAR"],
    corrections,
    [null, null],
  );
  assert.match(calls[0].url, /\/xlsx$/);
  assert.match(calls[1].url, /\/xlsx\/worksheets$/);
  assert.equal(
    new URL(calls[2].url, "http://localhost").searchParams.get("sheetName"),
    "A & B",
  );
  assert.deepEqual(JSON.parse(calls[3].options.body), {
    expectedRevision: 2,
    configuration: config,
    columnNames: ["Amount", "Note"],
  });
  assert.deepEqual(JSON.parse(calls[4].options.body), {
    expectedRevision: 3,
    columnTypes: ["DECIMAL(38,2)", "VARCHAR"],
    manualCorrections: corrections,
    dateFormats: [null, null],
  });
});

test("Excel addresses preserve row and column coordinates up to the worksheet boundary", () => {
  for (const column of [1, 26, 27, 256, 512, 16384]) {
    assert.deepEqual(parseAddress(address(1048576, column)), {
      row: 1048576,
      column,
    });
  }
  for (const invalid of [
    "XFE1",
    "XFD1048577",
    "A0",
    "A-1",
    "1B",
    "A1:C2:D3",
    "B2:A1",
  ])
    assert.equal(parseRange(invalid), null);
  assert.deepEqual(parseRange(" b2 : aa51 "), {
    startRow: 2,
    endRow: 51,
    startColumn: 2,
    endColumn: 27,
  });
  assert.deepEqual(parseRange("A1"), {
    startRow: 1,
    endRow: 1,
    startColumn: 1,
    endColumn: 1,
  });
});

test("cancelling the workspace stops validation but still allows session cleanup", async (t) => {
  const operation = new AbortController();
  const started = Promise.withResolvers();
  const calls = [];
  t.mock.method(globalThis, "fetch", async (url, options) => {
    calls.push(options.method);
    if (options.method === "DELETE") return new Response(null, { status: 204 });
    started.resolve();
    return new Promise((_, reject) =>
      options.signal.addEventListener(
        "abort",
        () => reject(options.signal.reason),
        { once: true },
      ),
    );
  });
  const sessions = createApiAdapter().importSessions;
  const scoped = sessions.withOperationSignal(() => operation.signal);
  const validation = scoped.workbook.validate(
    "session",
    5,
    ["DATE"],
    [],
    [null],
  );
  await started.promise;
  operation.abort();
  await assert.rejects(validation, { name: "AbortError" });
  await assert.rejects(scoped.workbook.sheets("session"), {
    name: "AbortError",
  });
  await sessions.cancel("session");
  assert.deepEqual(calls, ["POST", "DELETE"]);
});
