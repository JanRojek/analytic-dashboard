import { hashKey, type QueryClient } from "@tanstack/react-query";
import { ApiError } from "../../../data/api";
import { queryKeys } from "../../../data/queryKeys";
import type {
  DataAdapter,
  DashboardEditorState,
  DashboardListItem,
  PagedResult,
  EditorDashboard,
} from "../../../data/types";
import { matchesSavedWidgets } from "../editor/editorSnapshot";
import type { readThumbnailGeometry } from "./thumbnailSource";

export type ThumbnailWork = {
  token: string;
  pending?: boolean;
  visualRevision: number;
  previousPublicationId: string | null;
  published?: string;
};
export type ThumbnailContext = {
  client: QueryClient;
  adapter: DataAdapter;
  scope: string;
  id: string;
};
type Input = NonNullable<ReturnType<typeof readThumbnailGeometry>>;
type Operation = {
  key: string;
  token: string;
  controller: AbortController;
  snapshot?: DashboardEditorState;
  frozen: boolean;
  publishing: boolean;
  continued: boolean;
  done: Promise<void>;
};

// One producer, including cancelled work that has not finished unwinding.
// The query contains only metadata. DOM and promises never enter the cache.
let active: Operation | undefined;
export function currentCapture() {
  return active?.done;
}

function workHash(scope: string, id: string) {
  return hashKey(queryKeys.dashboards.thumbnailWork(scope, id));
}

export function matchesThumbnailSnapshot(
  expected: DashboardEditorState,
  actual: DashboardEditorState,
) {
  return (
    expected.dashboard.id === actual.dashboard.id &&
    expected.dashboard.revision === actual.dashboard.revision &&
    expected.dashboard.visualRevision === actual.dashboard.visualRevision &&
    expected.dashboard.thumbnailPublicationId ===
      actual.dashboard.thumbnailPublicationId &&
    matchesSavedWidgets(expected.widgets, actual.widgets)
  );
}

export function continueCapture(scope: string, target: DashboardEditorState) {
  const snapshot = active?.snapshot;
  if (
    active?.key === workHash(scope, target.dashboard.id) &&
    snapshot &&
    !active.controller.signal.aborted &&
    (active.frozen || active.publishing) &&
    matchesThumbnailSnapshot(target, snapshot)
  ) {
    active.continued = true;
    return true;
  }
  return false;
}

export function releasePreviousSource() {
  if (active && !active.publishing) active.controller.abort();
}

export function cancelOnEditorEntry(scope: string, id: string) {
  if (active?.key === workHash(scope, id) && !active.publishing)
    active.controller.abort();
}

export function runCapture(
  context: ThumbnailContext,
  controller: AbortController,
  dashboard: EditorDashboard,
  pending: boolean,
  run: (op: Operation) => Promise<void>,
) {
  const { client, scope, id } = context;
  const key = queryKeys.dashboards.thumbnailWork(scope, id);
  const editorHash = hashKey(queryKeys.dashboards.editorState(scope, id));
  const prior = active;
  releasePreviousSource();
  const token = crypto.randomUUID();
  const op: Operation = {
    key: hashKey(key),
    token,
    controller,
    frozen: false,
    publishing: false,
    continued: false,
    done: Promise.resolve(),
  };
  active = op;
  client.setQueryData<ThumbnailWork>(key, {
    token,
    pending,
    visualRevision: dashboard.visualRevision,
    previousPublicationId: dashboard.thumbnailPublicationId,
  });
  function clear() {
    if (client.getQueryData<ThumbnailWork>(key)?.token === token)
      client.setQueryData(key, null);
  }
  const unsubscribe = client.getQueryCache().subscribe(({ query, type }) => {
    if (
      type === "removed" &&
      (query.queryHash === op.key || query.queryHash === editorHash)
    )
      controller.abort();
  });
  const hide = () => {
    if (document.visibilityState !== "visible" && !op.publishing)
      controller.abort();
  };
  const deadline = setTimeout(() => controller.abort(), 20_000);
  document.addEventListener("visibilitychange", hide);
  const cancel = () => {
    if (!op.publishing) clear();
  };
  controller.signal.addEventListener("abort", cancel, { once: true });
  op.done = (async () => {
    try {
      if (prior) await prior.done.catch(() => {});
      controller.signal.throwIfAborted();
      await run(op);
    } finally {
      if (active === op) active = undefined;
      unsubscribe();
      clearTimeout(deadline);
      document.removeEventListener("visibilitychange", hide);
      controller.signal.removeEventListener("abort", cancel);
      clear();
    }
  })();
  return op.done;
}

export async function renderAndPublish(
  context: ThumbnailContext,
  op: Operation,
  snapshot: DashboardEditorState,
  source: Input,
  verifyServer: boolean,
  check: () => void,
  freeze?: () => void,
  verifyLive?: () => void,
) {
  const { client, adapter, scope, id } = context;
  const { dashboard } = snapshot;
  const { visualRevision, thumbnailPublicationId: previousPublicationId } =
    dashboard;
  const { signal } = op.controller;
  const dk = queryKeys.dashboards;
  const editorKey = dk.editorState(scope, id),
    key = dk.thumbnailWork(scope, id),
    listKey = dk.list(scope);
  const owns = () =>
    client.getQueryData<ThumbnailWork>(key)?.token === op.token;
  const validate = () => {
    signal.throwIfAborted();
    if (!owns()) throw Error("Thumbnail superseded");
    check();
  };
  validate();
  if (verifyServer) {
    const saved = await adapter.getDashboardEditorState(id, signal);
    validate();
    if (
      snapshot.dashboard.id !== id ||
      !matchesThumbnailSnapshot(snapshot, saved)
    ) {
      void client.invalidateQueries({ queryKey: listKey });
      return;
    }
  }
  op.snapshot = snapshot;
  const work = { token: op.token, visualRevision, previousPublicationId };
  client.setQueryData(key, work);
  const { captureDashboardThumbnail } =
    await import("./captureDashboardThumbnail");
  validate();
  const image = await captureDashboardThumbnail(
    source,
    signal,
    validate,
    freeze
      ? () => {
          validate();
          freeze();
          op.frozen = true;
        }
      : undefined,
  );
  validate();
  verifyLive?.();
  op.publishing = true;
  try {
    const { publicationId } = await adapter.publishDashboardThumbnail(
      id,
      image,
      { visualRevision, previousPublicationId },
    );
    await applyThumbnailPublication(context, snapshot, work, publicationId);
  } catch (error) {
    if (
      owns() &&
      error instanceof ApiError &&
      (error.status === 409 || error.status === 404) &&
      client.getQueryState(editorKey)
    ) {
      void client.invalidateQueries({
        queryKey: editorKey,
        refetchType: "none",
      });
      await client.cancelQueries({ queryKey: listKey });
      if (owns()) await client.invalidateQueries({ queryKey: listKey });
    }
  }
}

export async function applyThumbnailPublication(
  { client, scope, id }: ThumbnailContext,
  snapshot: DashboardEditorState,
  work: ThumbnailWork,
  publicationId: string,
) {
  const dk = queryKeys.dashboards;
  const key = dk.thumbnailWork(scope, id);
  const editorKey = dk.editorState(scope, id);
  const listKey = dk.list(scope);
  const { visualRevision, previousPublicationId } = work;
  const owns = () =>
    client.getQueryData<ThumbnailWork>(key)?.token === work.token &&
    !!client.getQueryState(editorKey);
  if (!owns()) return;

  // Invalidation alone reuses a list's initial fetch while it has no data.
  await client.cancelQueries({ queryKey: listKey });
  if (!owns()) return;

  const current = client.getQueryData<DashboardEditorState>(editorKey);
  if (current && matchesThumbnailSnapshot(snapshot, current)) {
    client.setQueryData(key, { ...work, published: publicationId });
    client.setQueryData(editorKey, {
      ...current,
      dashboard: {
        ...current.dashboard,
        thumbnailPublicationId: publicationId,
      },
    });
    const matches = (item: DashboardListItem) =>
      item.id === id &&
      item.visualRevision === visualRevision &&
      item.thumbnailPublicationId === previousPublicationId &&
      item.widgetCount === snapshot.widgets.length;
    client.setQueriesData<PagedResult<DashboardListItem>>(
      { queryKey: listKey },
      (page) =>
        page?.items.some(matches)
          ? {
              ...page,
              items: page.items.map((item) =>
                matches(item)
                  ? { ...item, thumbnailPublicationId: publicationId }
                  : item,
              ),
            }
          : page,
    );
  }
  if (previousPublicationId) {
    client.removeQueries({
      queryKey: dk.missingThumbnail(scope, id, previousPublicationId),
      exact: true,
    });
    void client.invalidateQueries({
      queryKey: dk.thumbnail(scope, id, previousPublicationId),
      refetchType: "none",
    });
  }
  await client.invalidateQueries({ queryKey: listKey });
}

export function canReusePublication(
  { scope, id, client }: ThumbnailContext,
  dashboard: EditorDashboard,
) {
  const pub = dashboard.thumbnailPublicationId;
  return (
    !!pub &&
    !client.getQueryData<boolean>(
      queryKeys.dashboards.missingThumbnail(scope, id, pub),
    )
  );
}
