import test, { before, after } from "node:test";
import assert from "node:assert/strict";
import { QueryClient, QueryObserver } from "@tanstack/react-query";
import { createServer } from "vite";
import { queryKeys } from "../src/data/queryKeys.ts";

let vite,
  createDashboardAutosave,
  ApiError,
  work,
  tilePosition,
  observeThumbnailAppearance;
let readSnapshotDrafts,
  removeObsoleteDraftMarkers,
  openSnapshotDraft,
  historyReturnTarget,
  focusMainContent;
before(async () => {
  vite = await createServer({
    configFile: false,
    optimizeDeps: { noDiscovery: true, include: [] },
    server: { middlewareMode: true, watch: null, hmr: false },
    appType: "custom",
  });
  ({ createDashboardAutosave } = await vite.ssrLoadModule(
    "/src/features/analytics/editor/useDashboardAutosave.ts",
  ));
  work = await vite.ssrLoadModule(
    "/src/features/analytics/thumbnails/thumbnailWork.ts",
  );
  ({ tilePosition, observeThumbnailAppearance } = await vite.ssrLoadModule(
    "/src/features/analytics/thumbnails/passiveThumbnail.ts",
  ));
  ({ ApiError } = await vite.ssrLoadModule("/src/data/api.ts"));
  ({ readSnapshotDrafts, removeObsoleteDraftMarkers, openSnapshotDraft } =
    await vite.ssrLoadModule(
      "/src/features/analytics/editor/editorSnapshotDraft.ts",
    ));
  ({ historyReturnTarget, focusMainContent } = await vite.ssrLoadModule(
    "/src/layout/navigationGuard.ts",
  ));
});
after(async () => await vite?.close());

const key = queryKeys.dashboards.editorState("scope", "board");
const writes = queryKeys.dashboards.writeWidgets("scope", "board");
const snapshot = (title) => ({
  widgets: [
    {
      id: "one",
      dashboardId: "board",
      title,
      type: "Kpi",
      datasetId: "sales",
      createdAtUtc: "2026",
      groupByColumn: "group",
      measureColumn: "total",
      aggregation: "Sum",
      layout: { x: 0, y: 0, width: 12, height: 20 },
    },
  ],
});
const metadata = (revision) => ({
  revision,
  visualRevision: revision + 10,
  thumbnailPublicationId: null,
});
function setup(t, { serverRevision = 1, recover = () => null } = {}) {
  const client = new QueryClient();
  const storage = new Map();
  const descriptor = Object.getOwnPropertyDescriptor(
    globalThis,
    "localStorage",
  );
  Object.defineProperty(globalThis, "localStorage", {
    configurable: true,
    value: {
      getItem: (k) => storage.get(k) ?? null,
      setItem: (k, v) => storage.set(k, v),
      removeItem: (k) => storage.delete(k),
      key: (index) => [...storage.keys()][index] ?? null,
      get length() {
        return storage.size;
      },
    },
  });
  const initial = snapshot("server");
  const dashboard = { id: "board", name: "Board", ...metadata(serverRevision) };
  client.setQueryData(key, { dashboard, ...initial });
  const calls = [],
    errors = [];
  const adapter = { getDashboardEditorState: assert.fail };
  const recoveredDraft = recover();
  const save = createDashboardAutosave(
    {
      dashboardId: "board",
      draftKey: "draft",
      serverRevision,
      snapshot: recoveredDraft?.snapshot ?? initial,
      recoveredDraft,
      suspend: false,
    },
    client,
    "scope",
    adapter,
    (args) =>
      new Promise((resolve, reject) =>
        calls.push({ ...args, resolve, reject }),
      ),
    (error) => errors.push(error),
  );
  const unmount = save.mount();
  t.after(() => {
    unmount();
    client.clear();
    if (descriptor)
      Object.defineProperty(globalThis, "localStorage", descriptor);
    else delete globalThis.localStorage;
  });
  const change = (name) => save.observe(snapshot(name), serverRevision, false);
  return {
    save,
    change,
    unmount,
    calls,
    errors,
    storage,
    client,
    adapter,
    dashboard,
  };
}
const tick = () => new Promise((resolve) => setImmediate(resolve));

test("exit drains debounce once and releases the same-board entry only after acceptance", async (t) => {
  const { change, save, calls, client, unmount, storage } = setup(t);
  change("updated");
  const result = save.flush();
  assert.equal(save.flush(), result);
  assert.ok(client.getQueryData(writes));
  unmount();
  await tick();
  assert.equal(calls.length, 1);
  calls[0].resolve(metadata(2));
  assert.equal((await result).widgets[0].title, "updated");
  assert.equal(client.getQueryData(writes), null);
  assert.equal(storage.size, 0);
  await save.flush();
  assert.equal(calls.length, 1);
});
for (const failure of [false, true])
  test(
    "an active write serializes only the newest target, conflict=" + failure,
    async (t) => {
      const { change, save, calls, storage, unmount, errors } = setup(t);
      change("first");
      save.retry();
      await tick();
      change("second");
      change("last");
      const done = save.flush();
      unmount();
      assert.equal(calls.length, 1);
      if (failure) {
        calls[0].reject(
          new ApiError("conflict", 409, {
            expectedRevision: 1,
            currentRevision: 2,
          }),
        );
        assert.equal(await done, null);
        assert.equal(calls.length, 1);
        assert.equal(errors.length, 1);
        assert.equal(
          readSnapshotDrafts("draft")[0].snapshot.widgets[0].title,
          "last",
        );
      } else {
        calls[0].resolve(metadata(2));
        await tick();
        assert.deepEqual(
          calls.map((x) => [x.expectedRevision, x.updates[0].title]),
          [
            [1, "first"],
            [2, "last"],
          ],
        );
        calls[1].resolve(metadata(3));
        assert.equal((await done).dashboard.revision, 3);
        assert.equal(storage.size, 0);
      }
    },
  );
test("lost response confirms canonical content and invalidates the same caches as PUT", async (t) => {
  const { save, calls, storage, adapter, dashboard, client } = setup(t);
  const local = snapshot("  confirmed\u0085");
  Object.assign(local.widgets[0], {
    groupByColumn: " group",
    measureColumn: "total ",
    aggregation: "sum",
  });
  save.observe(local, 1, false);
  const dependencies = [
    queryKeys.dashboards.list("scope"),
    queryKeys.dashboards.detail("scope", "board"),
    queryKeys.dashboards.widgets("scope", "board"),
    queryKeys.datasets.usage("scope", "sales"),
  ];
  for (const key of dependencies) client.setQueryData(key, {});
  const foreign = queryKeys.dashboards.list("other");
  client.setQueryData(foreign, {});
  adapter.getDashboardEditorState = async () => ({
    dashboard: { ...dashboard, ...metadata(2) },
    ...snapshot("confirmed"),
  });
  const result = save.flush();
  await tick();
  const [submitted] = calls[0].updates;
  assert.deepEqual(
    [
      submitted.title,
      submitted.groupByColumn,
      submitted.measureColumn,
      submitted.aggregation,
    ],
    ["confirmed", "group", "total", "Sum"],
  );
  calls[0].reject(new ApiError("lost", 0));
  const saved = await result;
  assert.equal(saved.dashboard.revision, 2);
  assert.equal(saved.widgets[0].title, "confirmed");
  for (const key of dependencies)
    assert.ok(client.getQueryState(key).isInvalidated);
  assert.equal(client.getQueryState(foreign).isInvalidated, false);
  assert.equal(calls.length, 1);
  assert.equal(storage.size, 0);
});
test("late response cannot restore a previous session", async (t) => {
  const { change, save, calls, client, errors } = setup(t);
  change("first");
  save.retry();
  await tick();
  change("last");
  const result = save.flush();
  client.clear();
  calls[0].resolve(metadata(2));
  assert.equal(await result, null);
  assert.equal(calls.length, 1);
  assert.equal(client.getQueryData(key), undefined);
  assert.equal(errors.length, 0);
  assert.equal(
    readSnapshotDrafts("draft")[0].snapshot.widgets[0].title,
    "last",
  );
});

test("a late PUT clears only the draft owned by the submitting history", async (t) => {
  const { change, save, calls } = setup(t);
  change("First editor");
  const original = save.flush();
  await tick();

  const other = openSnapshotDraft("draft");
  other.save(snapshot("Second editor"), 1);

  calls[0].resolve(metadata(2));
  await original;
  assert.deepEqual(
    readSnapshotDrafts("draft").map((draft) => draft.snapshot.widgets[0].title),
    ["Second editor"],
  );
  assert.deepEqual(readSnapshotDrafts("other-account:board"), []);
});

for (const sourceChange of ["changes", "clears"]) {
  test(`recovery in conflict survives when the source editor ${sourceChange} its draft`, async (t) => {
    let source;
    const { save, calls, unmount } = setup(t, {
      serverRevision: 2,
      recover: () => {
        source = openSnapshotDraft("draft");
        source.save(snapshot("Recovered edit"), 1);
        return readSnapshotDrafts("draft")[0];
      },
    });

    assert.equal(save.getState().status, "conflict");
    assert.equal(save.getState().recoverable, true);
    assert.equal(readSnapshotDrafts("draft").length, 2);
    if (sourceChange === "changes")
      source.save(snapshot("Newer source edit"), 1);
    else source.clearOwn();

    assert.equal(await save.flush(), null);
    unmount();
    const remaining = readSnapshotDrafts("draft");
    assert.equal(remaining.length, sourceChange === "changes" ? 2 : 1);
    assert.equal(
      remaining.find(
        (draft) => draft.snapshot.widgets[0].title === "Recovered edit",
      )?.baseRevision,
      1,
    );
    assert.equal(calls.length, 0);
  });
}

for (const action of ["discards", "saves"]) {
  test(`a recovering history that ${action} its copy leaves the source visible and intact`, async (t) => {
    let sourceRecord;
    const { save, calls, storage } = setup(t, {
      recover: () => {
        const source = openSnapshotDraft("draft");
        source.save(snapshot("Source edit"), 1);
        sourceRecord = readSnapshotDrafts("draft")[0];
        return sourceRecord;
      },
    });

    if (action === "discards") {
      save.discard();
      assert.equal(save.getState().recoverable, false);
    } else {
      const result = save.flush();
      await tick();
      calls[0].resolve(metadata(2));
      await result;
    }

    assert.deepEqual(readSnapshotDrafts("draft"), [sourceRecord]);
    assert.deepEqual([...storage.keys()], [sourceRecord.key]);
  });
}
test("a late PUT cannot replace a newer editor-state or erase its recovery target", async (t) => {
  const { change, save, calls, client, dashboard } = setup(t);
  change("my pending edit");
  const result = save.flush();
  await tick();
  const newer = {
    dashboard: { ...dashboard, ...metadata(3) },
    ...snapshot("newer server edit"),
  };
  client.setQueryData(key, newer);
  calls[0].resolve(metadata(2));
  assert.equal(await result, null);
  assert.deepEqual(client.getQueryData(key), newer);
  assert.equal(save.getState().status, "conflict");
  assert.equal(
    readSnapshotDrafts("draft")[0].snapshot.widgets[0].title,
    "my pending edit",
  );
});

test("full snapshot mismatch after an ambiguous response preserves the recovery record", async (t) => {
  const { change, save, calls, adapter, dashboard } = setup(t);
  change("target");
  adapter.getDashboardEditorState = async () => ({
    dashboard: { ...dashboard, ...metadata(2) },
    ...snapshot("different"),
  });
  const result = save.flush();
  await tick();
  calls[0].reject(new ApiError("lost", 0));
  assert.equal(await result, null);
  assert.equal(save.getState().status, "conflict");
  assert.equal(
    readSnapshotDrafts("draft")[0].snapshot.widgets[0].title,
    "target",
  );
  assert.equal(calls.length, 1);
});

test("suspended history is flushed, but a blank title never reaches the API", async (t) => {
  const { save, calls } = setup(t);
  save.observe(snapshot("  "), 1, true);
  assert.equal(save.canFlush(), false);
  assert.equal(await save.flush(), null);
  assert.equal(calls.length, 0);
  assert.equal(readSnapshotDrafts("draft").length, 1);
  save.observe(snapshot("last input"), 1, true);
  const result = save.flush();
  await tick();
  assert.equal(calls[0].updates[0].title, "last input");
  calls[0].resolve(metadata(2));
  assert.equal((await result).dashboard.revision, 2);
});
test("a layout conflict can be corrected and written with the same revision", async (t) => {
  const { change, save, calls } = setup(t);
  change("with an overlap");
  const first = save.flush();
  await tick();
  calls[0].reject(new ApiError("Two or more widgets overlap.", 409));
  assert.equal(await first, null);
  assert.deepEqual(save.getState(), {
    status: "error",
    error: "Two or more widgets overlap.",
    recoverable: true,
  });

  change("corrected");
  const second = save.flush();
  await tick();
  assert.equal(calls[1].expectedRevision, 1);
  calls[1].resolve(metadata(2));
  assert.equal((await second).widgets[0].title, "corrected");
});

test("a storage failure is not reported as recoverable", async (t) => {
  const { change, save } = setup(t);
  localStorage.setItem = () => {
    throw new DOMException("Full", "QuotaExceededError");
  };
  change("could not persist");
  assert.deepEqual(save.getState(), {
    status: "error",
    error: "Your browser could not preserve the latest dashboard changes.",
    recoverable: false,
  });
  assert.equal(await save.flush(), null);
});

test("a failed independent copy of a recovered draft reports it is not recoverable", (t) => {
  const { save } = setup(t, {
    serverRevision: 2,
    recover: () => {
      const source = openSnapshotDraft("draft");
      source.save(snapshot("Source edit"), 1);
      const [recovered] = readSnapshotDrafts("draft");
      localStorage.setItem = () => {
        throw new DOMException("Full", "QuotaExceededError");
      };
      return recovered;
    },
  });
  assert.equal(save.getState().status, "conflict");
  assert.equal(save.getState().recoverable, false);
  assert.match(save.getState().error, /could not preserve/);
});

test("obsolete resolution markers never hide drafts and can be removed without deleting a snapshot", (t) => {
  const { storage } = setup(t);
  const raw = JSON.stringify({
    version: 1,
    baseRevision: 1,
    snapshot: snapshot("Legacy edit"),
  });
  storage.set("draft", raw);
  storage.set("draft:resolved", raw);
  const source = openSnapshotDraft("draft");
  source.save(snapshot("Current source edit"), 1);
  const current = readSnapshotDrafts("draft").find(
    (draft) => draft.key !== "draft",
  );
  const marker = current.key + ":resolved";
  storage.set(marker, JSON.parse(storage.get(current.key)).recordId);
  storage.set("draft:history:missing:resolved", "orphan");
  storage.set("other-account:board:resolved", "outside scope");

  assert.deepEqual(
    readSnapshotDrafts("draft").map((draft) => draft.snapshot.widgets[0].title),
    ["Legacy edit", "Current source edit"],
  );
  const legacyCopy = openSnapshotDraft("draft");
  legacyCopy.save(readSnapshotDrafts("draft")[0].snapshot, 1);
  legacyCopy.clearOwn();
  removeObsoleteDraftMarkers("draft");

  assert.deepEqual(
    [...storage.keys()].sort(),
    [current.key, "draft", "other-account:board:resolved"].sort(),
  );
  assert.equal(storage.get("draft"), raw);
  assert.equal(readSnapshotDrafts("draft").length, 2);
});

test("skip link moves focus without adding a fragment history entry", (t) => {
  const descriptor = Object.getOwnPropertyDescriptor(globalThis, "document");
  let selected,
    focused = false,
    prevented = false;
  Object.defineProperty(globalThis, "document", {
    configurable: true,
    value: {
      getElementById: (id) => {
        selected = id;
        return {
          focus: () => {
            focused = true;
          },
        };
      },
    },
  });
  t.after(() => {
    if (descriptor) Object.defineProperty(globalThis, "document", descriptor);
    else delete globalThis.document;
  });
  focusMainContent({ button: 0, ctrlKey: true, preventDefault: assert.fail });
  assert.equal(focused, false);
  focusMainContent({
    button: 0,
    preventDefault: () => {
      prevented = true;
    },
  });
  assert.equal(selected, "main-content");
  assert.ok(focused && prevented);
});

test("cancelled history traversals target existing entries in both directions", () => {
  const origin = {
    path: "/dashboards/board/edit",
    index: 4,
    nativeKey: "editor",
  };
  assert.deepEqual(historyReturnTarget(origin, { path: "/dashboards" }), null);
  assert.deepEqual(
    historyReturnTarget(origin, { path: "/dashboards", nativeKey: "fragment" }),
    { key: "editor" },
  );
  assert.deepEqual(
    historyReturnTarget(origin, { path: "/dashboards", index: 3 }),
    { delta: 1 },
  );
  assert.deepEqual(
    historyReturnTarget(origin, { path: "/dashboards", index: 5 }),
    { delta: -1 },
  );
});

test("publication replaces a cold list fetch and preserves other cached publications", async (t) => {
  const { client, dashboard } = setup(t);
  const scope = "scope",
    id = "board";
  const listPage = queryKeys.dashboards.page(scope, 1, 25);
  const otherPage = queryKeys.dashboards.page(scope, 2, 25);
  const workKey = queryKeys.dashboards.thumbnailWork(scope, id);
  const currentWork = {
    token: "work",
    visualRevision: dashboard.visualRevision,
    previousPublicationId: null,
  };
  const page = (thumbnailPublicationId) => ({
    items: [
      {
        id,
        visualRevision: dashboard.visualRevision,
        widgetCount: 1,
        thumbnailPublicationId,
      },
    ],
  });
  client.setQueryData(workKey, currentWork);
  client.setQueryData(otherPage, page("different-publication"));
  const calls = [];
  const observer = new QueryObserver(client, {
    queryKey: listPage,
    queryFn: ({ signal }) =>
      new Promise((resolve) => calls.push({ signal, resolve })),
  });
  const unsubscribe = observer.subscribe(() => {});
  try {
    assert.equal(calls.length, 1);
    const updating = work.applyThumbnailPublication(
      { client, scope, id },
      client.getQueryData(key),
      currentWork,
      "published",
    );
    await tick();
    assert.equal(calls[0].signal.aborted, true);
    assert.equal(calls.length, 2);
    assert.equal(client.getQueryData(workKey).published, "published");
    calls[1].resolve(page("published"));
    await updating;
    calls[0].resolve(page(null));
    await tick();
    assert.equal(
      client.getQueryData(listPage).items[0].thumbnailPublicationId,
      "published",
    );
    assert.equal(
      client.getQueryData(otherPage).items[0].thumbnailPublicationId,
      "different-publication",
    );
  } finally {
    unsubscribe();
  }
});

test("a passive thumbnail ignores no-op appearance mutations and cancels on real changes", (t) => {
  const attrs = new Map([["class", ""]]);
  const body = { getAttribute: (name) => attrs.get(name) ?? null };
  const root = { getAttribute: () => "light" };
  let notify;
  const watched = [];
  const original = Object.getOwnPropertyDescriptors(globalThis);
  Object.defineProperties(globalThis, {
    document: { configurable: true, value: { body, documentElement: root } },
    MutationObserver: {
      configurable: true,
      value: class {
        constructor(callback) {
          notify = callback;
        }
        observe(target, options) {
          watched.push({ target, options });
        }
      },
    },
  });
  t.after(() => {
    for (const key of ["document", "MutationObserver"]) {
      if (original[key]) Object.defineProperty(globalThis, key, original[key]);
      else delete globalThis[key];
    }
  });

  let cancellations = 0;
  observeThumbnailAppearance(() => cancellations++);
  assert.deepEqual(
    watched.map(({ target }) => target),
    [root, body],
  );
  assert.ok(watched.every(({ options }) => options.attributeOldValue));

  notify([
    { target: body, attributeName: "class", oldValue: "" },
    {
      target: root,
      attributeName: "data-mantine-color-scheme",
      oldValue: "light",
    },
  ]);
  assert.equal(cancellations, 0);

  attrs.set("style", "color: red");
  notify([{ target: body, attributeName: "style", oldValue: null }]);
  assert.equal(cancellations, 1);

  notify([
    { target: body, attributeName: "class", oldValue: "" },
    { target: body, attributeName: "class", oldValue: "dark" },
  ]);
  assert.equal(
    cancellations,
    2,
    "A change followed by a revert still invalidates the source.",
  );
});

test("grid destination uses the dashboard columns, pitch and sibling edge rounding", () => {
  const widget = snapshot("one").widgets[0];
  const second = { ...widget, layout: { ...widget.layout, x: 12, y: 20 } };
  const left = tilePosition(widget, 1001),
    right = tilePosition(second, 1001);
  assert.equal(left.height, 328);
  assert.equal(right.top, 340);
  assert.equal(right.left - left.width, 12);
  assert.equal(right.left + right.width, 1001);
});

test("superseding a capture preserves the new token and waits for actual renderer release", async (t) => {
  const { client, dashboard } = setup(t);
  const context = { client, scope: "scope", id: "board" };
  const descriptor = Object.getOwnPropertyDescriptor(globalThis, "document");
  Object.defineProperty(globalThis, "document", {
    configurable: true,
    value: new EventTarget(),
  });
  t.after(() => {
    if (descriptor) Object.defineProperty(globalThis, "document", descriptor);
    else delete globalThis.document;
  });
  const old = new AbortController();
  const next = new AbortController();
  const key = queryKeys.dashboards.thumbnailWork("scope", "board");
  let release;
  const hold = new Promise((r) => (release = r));
  const first = work.runCapture(context, old, dashboard, false, () => hold);
  const original = client.getQueryData(key).token;
  let entered = false;
  const after = work.runCapture(context, next, dashboard, true, async (op) => {
    entered = true;
    assert.equal(client.getQueryData(key).token, op.token);
  });
  const replacement = client.getQueryData(key).token;
  assert.notEqual(original, replacement);
  assert.equal(old.signal.aborted, true);
  await tick();
  assert.equal(entered, false);
  assert.equal(client.getQueryData(key).token, replacement);
  release();
  await Promise.all([first, after]);
  assert.ok(entered);
  assert.equal(work.currentCapture(), undefined);
  assert.equal(client.getQueryData(key), null);
});
test("equivalent histories and an equivalent edit during PUT don't write twice", async (t) => {
  const { change, save, calls, storage } = setup(t);
  change("server");
  assert.equal((await save.flush()).dashboard.revision, 1);
  assert.equal(calls.length, 0);
  change("one");
  save.retry();
  await tick();
  change("two");
  change("one");
  const result = save.flush();
  calls[0].resolve(metadata(2));
  assert.equal((await result).dashboard.revision, 2);
  assert.equal(storage.size, 0);
  assert.equal(calls.length, 1);
});

test("incomplete success requires a matching editor state and keeps the draft on failure", async (t) => {
  const { change, save, calls, adapter, errors } = setup(t);
  change("uncertain");
  let reads = 0;
  adapter.getDashboardEditorState = async () => {
    reads++;
    throw new Error("offline");
  };
  const result = save.flush();
  await tick();
  calls[0].resolve({});
  assert.equal(await result, null);
  assert.equal(reads, 1);
  assert.equal(calls.length, 1);
  assert.equal(errors.length, 1);
  assert.equal(
    readSnapshotDrafts("draft")[0].snapshot.widgets[0].title,
    "uncertain",
  );
});

test("frozen work continues only for the exact saved snapshot, scope and publication", async (t) => {
  const { client, dashboard } = setup(t);
  const context = { client, scope: "scope", id: "board" };
  const descriptor = Object.getOwnPropertyDescriptor(globalThis, "document");
  Object.defineProperty(globalThis, "document", {
    configurable: true,
    value: new EventTarget(),
  });
  t.after(() => {
    if (descriptor) Object.defineProperty(globalThis, "document", descriptor);
    else delete globalThis.document;
  });
  const snapshot = client.getQueryData(key);
  await work.runCapture(
    context,
    new AbortController(),
    dashboard,
    false,
    async (op) => {
      op.snapshot = snapshot;
      assert.equal(work.continueCapture("scope", snapshot), false);
      op.frozen = true;
      for (const update of [
        { revision: 3 },
        { visualRevision: 24 },
        { thumbnailPublicationId: "other" },
      ]) {
        assert.equal(
          work.continueCapture("scope", {
            ...snapshot,
            dashboard: { ...dashboard, ...update },
          }),
          false,
        );
      }
      assert.equal(work.continueCapture("other", snapshot), false);
      assert.equal(
        work.continueCapture("scope", { dashboard, widgets: [] }),
        false,
      );
      assert.equal(work.continueCapture("scope", snapshot), true);
    },
  );
});
