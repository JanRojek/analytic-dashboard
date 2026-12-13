import { useCallback, useLayoutEffect, useRef, type RefObject } from "react";
import { hashKey, useQueryClient } from "@tanstack/react-query";

import {
  currentCapture,
  runCapture,
  renderAndPublish,
  continueCapture,
  canReusePublication,
} from "./thumbnailWork";
import { copyThumbnailSource, finishThumbnail } from "./passiveThumbnail";
import { queryKeys } from "../../../data/queryKeys";
import type {
  DashboardEditorState,
  EditorDashboard,
  QueryItem,
  Widget,
} from "../../../data/types";
import { useSession } from "../../../session/SessionContext";
import { nextFrame, waitForIdle } from "./thumbnailScheduling";
import { matchesSavedWidgets } from "../editor/editorSnapshot";
import {
  readThumbnailGeometry,
  readThumbnailResults,
  widgetChartKey,
} from "./thumbnailSource";

const viewIdleDelay = 900;
const editorIdleDelay = 1_500;
const editorCooldown = 6_000;
const maxAttempts = 3;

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
  const lastVisualRevision = useRef(dashboard.visualRevision);

  useLayoutEffect(() => {
    if (!enabled || mode !== "api" || widgets.length === 0) return;

    let canvas = paper.current?.querySelector<HTMLElement>(".dashboard-canvas");
    if (!canvas) return;

    const { id, revision, visualRevision, thumbnailPublicationId } = dashboard;
    const editorKey = queryKeys.dashboards.editorState(cacheScope, id);

    const writes = {
      mutationKey: queryKeys.dashboards.writeWidgets(cacheScope, id),
      exact: true,
    };
    const writeHash = hashKey(writes.mutationKey);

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
    let operation: { continued: boolean; publishing: boolean } | undefined;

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
      if (
        finished ||
        operation?.publishing ||
        (frozen && (operation?.continued || inLibrary()))
      )
        return;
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
                // Autosave has already waited for a quiet editor. Only the
                // first attempt on a newly confirmed revision can start early.
                lastVisualRevision.current === visualRevision
                  ? editorIdleDelay
                  : 0,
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
        // A lazy route transition can leave the editor mounted briefly.
        if (
          inLibrary() ||
          !sourceIsCurrent() ||
          document.fonts.status !== "loaded" ||
          (editing &&
            document.body.classList.contains("aperture-canvas-interacting"))
        )
          return;

        const activeCapture = currentCapture();
        if (activeCapture) {
          await activeCapture.catch(() => {});
          if (!attempt.signal.aborted) changed();
          return;
        }

        const currentGeometry =
          canvas && readThumbnailGeometry(canvas, widgets);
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

        frozen = false;
        operation = undefined;
        attempts++;
        if (editing) {
          lastEditorAttempt.current = performance.now();
          lastVisualRevision.current = visualRevision;
        }

        const viewport = {
          width: window.innerWidth,
          height: window.innerHeight,
        };
        const { signal } = attempt;

        function requireSource() {
          signal.throwIfAborted();
          const box = frozen ? null : canvas?.getBoundingClientRect();
          if (
            !sourceIsCurrent() ||
            document.visibilityState !== "visible" ||
            (!attached && !operation?.continued && !inLibrary()) ||
            (!frozen &&
              (!canvas?.isConnected ||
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
          const current = canvas && readThumbnailGeometry(canvas, widgets);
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

        const context = { client, adapter, scope: cacheScope, id };
        await runCapture(context, attempt, dashboard, false, async (op) => {
          operation = op;
          await renderAndPublish(
            context,
            op,
            { dashboard, widgets },
            geometry,
            editing,
            requireSource,
            editing
              ? () => {
                  verifyGeometry();
                  frozen = true;
                  geometry.tiles.length = 0;
                }
              : undefined,
            editing ? undefined : verifyGeometry,
          );
          finished = true;
        });
      } catch {
        if (!attempt.signal.aborted) finished = true;
      } finally {
        if (pending === attempt) pending = undefined;
      }
    }

    const observer = new MutationObserver(changed);
    observer.observe(canvas, {
      attributes: true,
      childList: true,
      characterData: true,
      subtree: true,
    });
    const resize = new ResizeObserver(changed);
    resize.observe(canvas);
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
    function activatesNavigation(event: Event) {
      return (
        event.target instanceof Element &&
        Boolean(event.target.closest("a[href], .canvas-back"))
      );
    }
    function pointerActivity(event: PointerEvent) {
      pointerPressed = event.type !== "pointercancel" && event.buttons !== 0;
      if (
        frozen &&
        (activatesNavigation(event) ||
          (event.type === "pointermove" && !pointerPressed))
      )
        return;
      changed();
    }
    function keyActivity(event: KeyboardEvent) {
      if (
        frozen &&
        activatesNavigation(event) &&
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
      if (
        !operation?.publishing &&
        (!frozen || (!operation?.continued && !inLibrary()))
      )
        pending?.abort();
      observer.disconnect();
      resize.disconnect();
      canvas = undefined;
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

  const detached = useRef<(() => void) | null>(null);
  useLayoutEffect(
    () => () => {
      detached.current?.();
      detached.current = null;
    },
    [],
  );
  return useCallback(
    (
      target: Widget[],
      saved: Promise<DashboardEditorState | null>,
      unchanged: boolean,
    ) => {
      if (!editing || mode !== "api" || !target.length) return;
      const context = { client, adapter, scope: cacheScope, id: dashboard.id };
      if (
        unchanged &&
        matchesSavedWidgets(target, widgets) &&
        (continueCapture(cacheScope, { dashboard, widgets }) ||
          canReusePublication(context, dashboard))
      )
        return;
      const canvas =
        paper.current?.querySelector<HTMLElement>(".dashboard-canvas");
      if (!canvas) return;
      // Thumbnail preparation is best effort. A failure must never interrupt a save or navigation.
      try {
        const candidate = copyThumbnailSource(
          canvas,
          target,
          client,
          cacheScope,
        );
        if (!candidate) return;
        const removed = new Promise<void>((resolve) => {
          detached.current = resolve;
        });
        finishThumbnail(context, dashboard, target, candidate, saved, removed);
      } catch {
        /* Unsupported visual source. */
      }
    },
    [editing, mode, client, adapter, cacheScope, dashboard, widgets, paper],
  );
}
