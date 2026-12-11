import { useEffect, type RefObject } from "react";
import { hashKey, useQueryClient } from "@tanstack/react-query";

import { ApiError } from "../../../data/api";
import { queryKeys } from "../../../data/queryKeys";
import type {
  DashboardEditorState,
  DashboardListItem,
  EditorDashboard,
  PagedResult,
  QueryItem,
  Widget,
} from "../../../data/types";
import { useSession } from "../../../session/SessionContext";
import { nextFrame, waitForIdle } from "./thumbnailScheduling";
import {
  readThumbnailGeometry,
  readThumbnailResults,
  widgetChartKey,
} from "./thumbnailSource";

const idleDelay = 900;
const maxAttempts = 3;
let activeCapture: Promise<void> | undefined;

export function useDashboardThumbnailCapture({
  enabled,
  paper,
  dashboard,
  widgets,
}: {
  enabled: boolean;
  paper: RefObject<HTMLDivElement | null>;
  dashboard: EditorDashboard;
  widgets: Widget[];
}) {
  const { adapter, cacheScope, mode } = useSession();
  const client = useQueryClient();

  useEffect(() => {
    if (!enabled || mode !== "api" || widgets.length === 0) return;

    const root = paper.current?.querySelector<HTMLElement>(".dashboard-canvas");
    if (!root) return;
    const canvas = root;

    const { id, revision, visualRevision, thumbnailPublicationId } = dashboard;
    const editorKey = queryKeys.dashboards.editorState(cacheScope, id);
    const writes = {
      mutationKey: queryKeys.dashboards.writeWidgets(cacheScope, id),
      exact: true,
    };
    const writeHash = hashKey(writes.mutationKey);
    const listKey = queryKeys.dashboards.list(cacheScope);
    const missingKey = thumbnailPublicationId
      ? queryKeys.dashboards.missingThumbnail(
          cacheScope,
          id,
          thumbnailPublicationId,
        )
      : null;

    if (missingKey && !client.getQueryData<boolean>(missingKey)) return;

    const relevantKeys = new Set([
      hashKey(editorKey),
      ...(missingKey ? [hashKey(missingKey)] : []),
      ...widgets
        .filter((widget) => widget.datasetId)
        .map((widget) => hashKey(widgetChartKey(cacheScope, widget))),
    ]);

    let timer: number | undefined;
    let pending: AbortController | undefined;
    let attempts = 0;
    let finished = false;

    function snapshotMatches(snapshot: DashboardEditorState | undefined) {
      return (
        snapshot?.widgets === widgets &&
        snapshot.dashboard.revision === revision &&
        snapshot.dashboard.visualRevision === visualRevision &&
        snapshot.dashboard.thumbnailPublicationId === thumbnailPublicationId
      );
    }

    function sourceIsCurrent() {
      const current = client.getQueryState<DashboardEditorState>(editorKey);
      return (
        current?.status === "success" &&
        current.fetchStatus === "idle" &&
        !current.isInvalidated &&
        client.isMutating(writes) === 0 &&
        snapshotMatches(current.data) &&
        (!missingKey || client.getQueryData<boolean>(missingKey) === true)
      );
    }

    function changed() {
      if (finished) return;
      pending?.abort();
      window.clearTimeout(timer);
      if (
        attempts < maxAttempts &&
        !pointerPressed &&
        document.visibilityState === "visible"
      )
        timer = window.setTimeout(() => void start(), idleDelay);
    }

    async function start() {
      if (finished || attempts >= maxAttempts) return;
      const attempt = new AbortController();
      pending = attempt;
      try {
        await waitForIdle(attempt.signal);
        await nextFrame(attempt.signal);
        await nextFrame(attempt.signal);
        if (!sourceIsCurrent() || document.fonts.status !== "loaded") return;

        if (activeCapture) {
          await activeCapture;
          if (!attempt.signal.aborted) changed();
          return;
        }

        const currentGeometry = readThumbnailGeometry(canvas, widgets);
        const currentResults =
          currentGeometry &&
          readThumbnailResults(currentGeometry.tiles, client, cacheScope);
        if (!currentGeometry || !currentResults) return;

        const geometry = currentGeometry;
        const results = currentResults;
        if (observer.takeRecords().length > 0) {
          changed();
          return;
        }

        attempts++;
        const viewport = {
          width: window.innerWidth,
          height: window.innerHeight,
        };
        const { signal } = attempt;

        function requireSource() {
          signal.throwIfAborted();
          const box = canvas.getBoundingClientRect();
          if (
            !canvas.isConnected ||
            !sourceIsCurrent() ||
            document.visibilityState !== "visible" ||
            document.fonts.status !== "loaded" ||
            window.innerWidth !== viewport.width ||
            window.innerHeight !== viewport.height ||
            box.width !== geometry.width ||
            box.height !== geometry.height ||
            observer.takeRecords().length > 0 ||
            results.some(({ key, data }) => {
              const state = client.getQueryState<QueryItem[]>(key);
              return (
                state?.status !== "success" ||
                state.fetchStatus !== "idle" ||
                state.isInvalidated ||
                state.data !== data
              );
            })
          ) {
            attempt.abort();
            changed();
            signal.throwIfAborted();
          }
        }

        async function generateAndPublish() {
          const { captureDashboardThumbnail } =
            await import("./captureDashboardThumbnail");
          requireSource();
          const image = await captureDashboardThumbnail(
            geometry,
            signal,
            requireSource,
          );
          const current = readThumbnailGeometry(canvas, widgets);
          if (
            !current ||
            current.background !== geometry.background ||
            current.tiles.length !== geometry.tiles.length ||
            current.tiles.some((tile, index) => {
              const old = geometry.tiles[index];
              return (
                tile.node !== old.node ||
                tile.x !== old.x ||
                tile.y !== old.y ||
                tile.width !== old.width ||
                tile.height !== old.height
              );
            })
          ) {
            changed();
            signal.throwIfAborted();
          }
          requireSource();

          // The image is frozen. A route change need not await or cancel its PUT.
          // The session-bound adapter and the server's CAS still fence the write.
          finished = true;
          try {
            const { publicationId } = await adapter.publishDashboardThumbnail(
              id,
              image,
              {
                visualRevision,
                previousPublicationId: thumbnailPublicationId,
              },
            );
            if (!client.getQueryState(editorKey)) return;

            if (
              snapshotMatches(
                client.getQueryData<DashboardEditorState>(editorKey),
              )
            ) {
              client.setQueryData<DashboardEditorState>(
                editorKey,
                (state) =>
                  state && {
                    ...state,
                    dashboard: {
                      ...state.dashboard,
                      thumbnailPublicationId: publicationId,
                    },
                  },
              );
              client.setQueriesData<PagedResult<DashboardListItem>>(
                { queryKey: listKey },
                (page) => {
                  if (
                    !page?.items.some(
                      (item) =>
                        item.id === id &&
                        item.thumbnailPublicationId ===
                          thumbnailPublicationId &&
                        item.widgetCount === widgets.length,
                    )
                  )
                    return page;

                  return {
                    ...page,
                    items: page.items.map((item) =>
                      item.id === id
                        ? { ...item, thumbnailPublicationId: publicationId }
                        : item,
                    ),
                  };
                },
              );
            }

            if (missingKey)
              client.removeQueries({ queryKey: missingKey, exact: true });
            if (thumbnailPublicationId) {
              await client.invalidateQueries({
                queryKey: queryKeys.dashboards.thumbnail(
                  cacheScope,
                  id,
                  thumbnailPublicationId,
                ),
                refetchType: "none",
              });
            }
            void client.invalidateQueries({ queryKey: listKey });
          } catch (error) {
            if (
              error instanceof ApiError &&
              error.status === 409 &&
              client.getQueryState(editorKey)
            ) {
              void client.invalidateQueries({
                queryKey: editorKey,
                refetchType: "none",
              });
              void client.invalidateQueries({ queryKey: listKey });
            }
          }
        }

        activeCapture = generateAndPublish()
          .catch(() => {
            if (!attempt.signal.aborted) finished = true;
          })
          .finally(() => {
            activeCapture = undefined;
          });
        await activeCapture;
      } catch {
        if (!attempt.signal.aborted) finished = true;
      } finally {
        if (pending === attempt) pending = undefined;
      }
    }

    const observer = new MutationObserver(changed);
    observer.observe(root, {
      attributes: true,
      childList: true,
      characterData: true,
      subtree: true,
    });
    const resize = new ResizeObserver(changed);
    resize.observe(root);
    const unsubscribe = client.getQueryCache().subscribe(({ type, query }) => {
      if (
        (type === "updated" || type === "removed") &&
        relevantKeys.has(query.queryHash)
      )
        changed();
    });
    const unsubscribeWrites = client
      .getMutationCache()
      .subscribe(({ type, mutation }) => {
        if (
          type === "updated" &&
          mutation.options.mutationKey &&
          hashKey(mutation.options.mutationKey) === writeHash
        )
          changed();
      });

    let pointerPressed = false;
    function pointerActivity(event: PointerEvent) {
      pointerPressed = event.type !== "pointercancel" && event.buttons !== 0;
      changed();
    }
    function blur() {
      pointerPressed = false;
      changed();
    }

    const pointerEvents = [
      "pointermove",
      "pointerdown",
      "pointerup",
      "pointercancel",
    ] as const;
    const activityEvents = ["keydown", "scroll", "resize"];
    const passiveCapture = { passive: true, capture: true };
    for (const event of pointerEvents)
      window.addEventListener(event, pointerActivity, passiveCapture);
    for (const event of activityEvents)
      window.addEventListener(event, changed, passiveCapture);
    window.addEventListener("blur", blur);
    document.addEventListener("visibilitychange", changed);
    document.fonts.addEventListener("loadingdone", changed);
    document.fonts.addEventListener("loadingerror", changed);
    changed();

    return () => {
      finished = true;
      window.clearTimeout(timer);
      pending?.abort();
      observer.disconnect();
      resize.disconnect();
      unsubscribe();
      unsubscribeWrites();
      for (const event of pointerEvents)
        window.removeEventListener(event, pointerActivity, true);
      for (const event of activityEvents)
        window.removeEventListener(event, changed, true);
      window.removeEventListener("blur", blur);
      document.removeEventListener("visibilitychange", changed);
      document.fonts.removeEventListener("loadingdone", changed);
      document.fonts.removeEventListener("loadingerror", changed);
    };
  }, [adapter, cacheScope, client, dashboard, enabled, mode, paper, widgets]);
}
