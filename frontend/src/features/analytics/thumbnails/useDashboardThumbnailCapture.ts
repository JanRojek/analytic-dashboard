import { useLayoutEffect, useRef, type RefObject } from "react";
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
  matchesSavedWidgets,
  readThumbnailGeometry,
  readThumbnailResults,
  widgetChartKey,
} from "./thumbnailSource";

const viewIdleDelay = 900;
const editorIdleDelay = 1_500;
const editorCooldown = 6_000;
const maxCaptureTime = 20_000;
const maxAttempts = 3;
let activeCapture: Promise<void> | undefined;

export function useDashboardThumbnailCapture({
  enabled,
  editing,
  paper,
  dashboard,
  widgets,
}: {
  enabled: boolean;
  editing: boolean;
  paper: RefObject<HTMLDivElement | null>;
  dashboard: EditorDashboard;
  widgets: Widget[];
}) {
  const { adapter, cacheScope, mode } = useSession();
  const client = useQueryClient();
  const lastEditorAttempt = useRef(-Infinity);

  useLayoutEffect(() => {
    if (!enabled || mode !== "api" || widgets.length === 0) return;

    const root = paper.current?.querySelector<HTMLElement>(".dashboard-canvas");
    if (!root) return;
    const canvas = root;

    const { id, revision, visualRevision, thumbnailPublicationId } = dashboard;
    const editorKey = queryKeys.dashboards.editorState(cacheScope, id);
    const workKey = queryKeys.dashboards.thumbnailWork(cacheScope, id);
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
    let attached = true;
    let frozen = false;

    const inLibrary = () =>
      window.location.pathname.replace(/\/$/, "") === "/dashboards";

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
      if (finished || (frozen && inLibrary())) return;
      pending?.abort();
      window.clearTimeout(timer);
      if (
        attempts < maxAttempts &&
        !pointerPressed &&
        document.visibilityState === "visible"
      )
        timer = window.setTimeout(
          () => void start(),
          editing
            ? Math.max(
                editorIdleDelay,
                editorCooldown -
                  (performance.now() - lastEditorAttempt.current),
              )
            : viewIdleDelay,
        );
    }

    async function start() {
      if (finished || attempts >= maxAttempts) return;
      const attempt = new AbortController();
      pending = attempt;
      try {
        await waitForIdle(attempt.signal);
        await nextFrame(attempt.signal);
        await nextFrame(attempt.signal);
        if (
          !sourceIsCurrent() ||
          document.fonts.status !== "loaded" ||
          (editing &&
            document.body.classList.contains("aperture-canvas-interacting"))
        )
          return;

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
        if (editing) lastEditorAttempt.current = performance.now();

        const viewport = {
          width: window.innerWidth,
          height: window.innerHeight,
        };
        const { signal } = attempt;

        function requireSource() {
          signal.throwIfAborted();
          const box = frozen ? null : canvas.getBoundingClientRect();
          if (
            !sourceIsCurrent() ||
            document.visibilityState !== "visible" ||
            (!attached && !inLibrary()) ||
            (!frozen &&
              (!canvas.isConnected ||
                document.fonts.status !== "loaded" ||
                window.innerWidth !== viewport.width ||
                window.innerHeight !== viewport.height ||
                box?.width !== geometry.width ||
                box?.height !== geometry.height ||
                observer.takeRecords().length > 0)) ||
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

        function verifyGeometry() {
          requireSource();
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
        }

        let publishing = false;

        async function generateAndPublish() {
          requireSource();
          if (editing) {
            // Autosave acknowledges the PUT, whose response contains metadata only.
            const saved = await adapter.getDashboardEditorState(id, signal);
            requireSource();
            if (
              saved.dashboard.revision !== revision ||
              saved.dashboard.visualRevision !== visualRevision ||
              saved.dashboard.thumbnailPublicationId !==
                thumbnailPublicationId ||
              !matchesSavedWidgets(widgets, saved.widgets)
            ) {
              void client.invalidateQueries({ queryKey: listKey });
              return;
            }
          }

          const { captureDashboardThumbnail } =
            await import("./captureDashboardThumbnail");
          requireSource();
          const image = await captureDashboardThumbnail(
            geometry,
            signal,
            requireSource,
            editing
              ? () => {
                  verifyGeometry();
                  frozen = true;
                }
              : undefined,
          );
          if (!frozen) verifyGeometry();
          requireSource();

          // The image is frozen. A route change need not await or cancel its PUT.
          // The session-bound adapter and the server's CAS still fence the write.
          finished = true;
          publishing = true;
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
                        item.visualRevision === visualRevision &&
                        item.thumbnailPublicationId ===
                          thumbnailPublicationId &&
                        item.widgetCount === widgets.length,
                    )
                  )
                    return page;

                  return {
                    ...page,
                    items: page.items.map((item) =>
                      item.id === id &&
                      item.visualRevision === visualRevision &&
                      item.thumbnailPublicationId === thumbnailPublicationId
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

        const abortOnHide = () => {
          if (document.visibilityState !== "visible") attempt.abort();
        };
        document.addEventListener("visibilitychange", abortOnHide);
        const deadline = window.setTimeout(
          () => attempt.abort(),
          maxCaptureTime,
        );
        client.setQueryData(workKey, {
          visualRevision,
          previousPublicationId: thumbnailPublicationId,
        });
        function clearWork() {
          client.setQueryData(
            workKey,
            (work: { visualRevision: number } | null | undefined) =>
              work?.visualRevision === visualRevision ? null : work,
          );
        }
        function clearCancelledWork() {
          if (!publishing) clearWork();
        }
        signal.addEventListener("abort", clearCancelledWork, { once: true });
        activeCapture = generateAndPublish()
          .catch(() => {
            if (!attempt.signal.aborted) finished = true;
          })
          .finally(() => {
            frozen = false;
            activeCapture = undefined;
            window.clearTimeout(deadline);
            document.removeEventListener("visibilitychange", abortOnHide);
            signal.removeEventListener("abort", clearCancelledWork);
            clearWork();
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
    function activatesLibrary(event: Event) {
      return (
        event.target instanceof Element &&
        Boolean(event.target.closest('a[href="/dashboards"], .canvas-back'))
      );
    }
    function pointerActivity(event: PointerEvent) {
      pointerPressed = event.type !== "pointercancel" && event.buttons !== 0;
      if (
        frozen &&
        (activatesLibrary(event) ||
          (event.type === "pointermove" && !pointerPressed))
      )
        return;
      changed();
    }
    function keyActivity(event: KeyboardEvent) {
      if (
        frozen &&
        activatesLibrary(event) &&
        (event.key === "Enter" || event.key === " ")
      )
        return;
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
    const activityEvents = ["scroll", "resize"];
    const passiveCapture = { passive: true, capture: true };
    for (const event of pointerEvents)
      window.addEventListener(event, pointerActivity, passiveCapture);
    for (const event of activityEvents)
      window.addEventListener(event, changed, passiveCapture);
    window.addEventListener("keydown", keyActivity, passiveCapture);
    window.addEventListener("blur", blur);
    document.addEventListener("visibilitychange", changed);
    document.fonts.addEventListener("loadingdone", changed);
    document.fonts.addEventListener("loadingerror", changed);
    changed();

    return () => {
      attached = false;
      finished = true;
      window.clearTimeout(timer);
      if (!frozen || !inLibrary()) pending?.abort();
      observer.disconnect();
      resize.disconnect();
      unsubscribe();
      unsubscribeWrites();
      for (const event of pointerEvents)
        window.removeEventListener(event, pointerActivity, true);
      for (const event of activityEvents)
        window.removeEventListener(event, changed, true);
      window.removeEventListener("keydown", keyActivity, true);
      window.removeEventListener("blur", blur);
      document.removeEventListener("visibilitychange", changed);
      document.fonts.removeEventListener("loadingdone", changed);
      document.fonts.removeEventListener("loadingerror", changed);
    };
  }, [
    adapter,
    cacheScope,
    client,
    dashboard,
    editing,
    enabled,
    mode,
    paper,
    widgets,
  ]);
}
