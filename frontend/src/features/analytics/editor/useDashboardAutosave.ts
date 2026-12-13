import {
  createElement,
  useLayoutEffect,
  useState,
  useSyncExternalStore,
} from "react";
import { useQueryClient, type QueryClient } from "@tanstack/react-query";
import { notificationsStore } from "@mantine/notifications";
import { Link } from "react-router-dom";
import { showToast } from "../../../components/feedback/showToast";
import { ApiError } from "../../../data/api";
import { useSession } from "../../../session/SessionContext";
import { queryKeys } from "../../../data/queryKeys";
import type {
  DashboardEditorState,
  DataAdapter,
  UpdateDashboardWidgetsResponse,
} from "../../../data/types";
import {
  invalidateWidgetDependencies,
  useUpdateDashboardWidgets,
} from "../../dashboards/hooks";
import {
  canonicalWidget,
  matchesSavedWidgets,
  toDashboardWidgetUpdates,
  trimWidgetText,
} from "./editorSnapshot";
import { openSnapshotDraft, type SnapshotDraft } from "./editorSnapshotDraft";
import type { EditorSnapshot } from "./editorState";

const AUTOSAVE_DELAY_MS = 800;
export type DashboardAutosaveStatus =
  "saved" | "pending" | "saving" | "invalid" | "error" | "conflict";
type Options = {
  enabled: boolean;
  suspend: boolean;
  dashboardId: string;
  draftKey: string;
  snapshot: EditorSnapshot;
  serverRevision: number;
  recoveredDraft: SnapshotDraft | null;
};

const conflictMessage =
  "This dashboard has a newer server version. Automatic saving has stopped to prevent overwriting it. Unsaved local edits have not been discarded.";
const storageMessage =
  "Your browser could not preserve the latest dashboard changes.";
const invalidMessage =
  "Complete every chart's title, group and measure to save.";

// One instance per mounted editing history. Only a submitted write and its
// latest target may outlive that history. Never capture the workspace or DOM.
export function createDashboardAutosave(
  initial: Options,
  client: QueryClient,
  scope: string,
  adapter: DataAdapter,
  mutate: ReturnType<typeof useUpdateDashboardWidgets>["mutateAsync"],
  report: (message: string) => void,
) {
  const { dashboardId: id, recoveredDraft } = initial;
  const draft = openSnapshotDraft(initial.draftKey);
  const editorKey = queryKeys.dashboards.editorState(scope, id);
  const writeKey = queryKeys.dashboards.writeWidgets(scope, id);
  const current = () => client.getQueryData<DashboardEditorState>(editorKey);
  let revision = recoveredDraft?.baseRevision ?? initial.serverRevision;
  let latest = initial.snapshot;
  let acknowledged: EditorSnapshot | null = recoveredDraft ? null : latest;
  function isSaved(snapshot: EditorSnapshot) {
    return (
      acknowledged !== null &&
      (acknowledged === snapshot ||
        matchesSavedWidgets(acknowledged.widgets, snapshot.widgets))
    );
  }
  let mounted = false,
    suspended = initial.suspend;
  let lastEdit = Date.now();
  let timer: ReturnType<typeof setTimeout> | undefined;
  let active: Promise<boolean> | undefined;
  let leaving: Promise<DashboardEditorState | null> | undefined;
  let owner: string | undefined;
  const owns = () =>
    !!current() &&
    (!owner ||
      client.getQueryData<{ owner: string }>(writeKey)?.owner === owner);
  let uncertain: EditorSnapshot | undefined;
  let recoverable = false;
  let state: {
    status: DashboardAutosaveStatus;
    error: string | null;
    recoverable: boolean;
  } = {
    status:
      revision !== initial.serverRevision
        ? "conflict"
        : recoveredDraft
          ? "pending"
          : "saved",
    error: revision !== initial.serverRevision ? conflictMessage : null,
    recoverable,
  };
  const listeners = new Set<() => void>();
  function set(status: DashboardAutosaveStatus, error: string | null = null) {
    if (
      state.status === status &&
      state.error === error &&
      state.recoverable === recoverable
    )
      return;
    state = { status, error, recoverable };
    for (const notify of listeners) notify();
  }
  function stop() {
    clearTimeout(timer);
    timer = undefined;
  }
  function fail(message: string, conflict = false) {
    stop();
    set(conflict ? "conflict" : "error", message);
    return false;
  }
  function preserve() {
    try {
      draft.save(latest, revision);
      recoverable = true;
      return true;
    } catch {
      recoverable = false;
      return false;
    }
  }

  function recover() {
    if (!isSaved(latest) || active || uncertain)
      return preserve() || fail(storageMessage);
    try {
      draft.clearOwn();
      recoverable = false;
      return true;
    } catch {
      return fail(storageMessage);
    }
  }
  function schedule() {
    stop();
    if (
      !mounted ||
      suspended ||
      active ||
      leaving ||
      state.status !== "pending"
    )
      return;
    timer = setTimeout(
      () => void submit(),
      Math.max(0, lastEdit + AUTOSAVE_DELAY_MS - Date.now()),
    );
  }

  async function accept(
    submitted: EditorSnapshot,
    base: number,
    result: UpdateDashboardWidgetsResponse,
    confirmedWidgets = submitted.widgets.map(canonicalWidget),
  ) {
    await client.cancelQueries({ queryKey: editorKey, exact: true });
    const cached = current();
    if (!cached || !owns()) return false;
    if (
      state.status === "conflict" ||
      (cached.dashboard.revision !== base &&
        (cached.dashboard.revision !== result.revision ||
          !matchesSavedWidgets(submitted.widgets, cached.widgets)))
    )
      return fail(conflictMessage, true);
    revision = result.revision;
    acknowledged = submitted;
    if (cached.dashboard.revision === base) {
      client.setQueryData<DashboardEditorState>(editorKey, {
        dashboard: {
          ...cached.dashboard,
          revision,
          visualRevision: result.visualRevision,
          thumbnailPublicationId: result.thumbnailPublicationId,
        },
        widgets: confirmedWidgets,
      });
    }
    invalidateWidgetDependencies(client, scope, id);
    const latestSaved = isSaved(latest);
    try {
      if (latestSaved) {
        draft.clearOwn();
        recoverable = false;
      } else if (!preserve()) {
        return fail(storageMessage);
      }
    } catch {
      return fail(
        "The server saved your changes, but local recovery could not be updated.",
      );
    }
    set(latestSaved ? "saved" : "pending");
    return true;
  }

  // A transport failure can mean that the response, not the write, was lost.
  // Never resend an ambiguous request without first reading the server.
  async function reconcile() {
    if (!uncertain) return true;
    const saved = await adapter.getDashboardEditorState(id);
    if (!current()) return false;
    if (saved.dashboard.id !== id) return fail(conflictMessage, true);
    const previous = uncertain;
    if (
      saved.dashboard.revision === revision + 1 &&
      matchesSavedWidgets(previous.widgets, saved.widgets)
    ) {
      uncertain = undefined;
      return accept(previous, revision, saved.dashboard, saved.widgets);
    }
    if (saved.dashboard.revision !== revision)
      return fail(conflictMessage, true);
    uncertain = undefined;
    return true;
  }
  async function write() {
    if (navigator.onLine === false)
      return fail("You're offline. Reconnect and check your local draft.");
    const submitted = latest;
    try {
      if (!(await reconcile())) return false;
      if (isSaved(submitted)) return true;
      if (!owns() || current()?.dashboard.revision !== revision)
        return fail(conflictMessage, true);
      if (!preserve()) return fail(storageMessage);
      const updates = toDashboardWidgetUpdates(submitted);
      if (
        updates.some(
          (w) => !w.title.trim() || !w.groupByColumn || !w.measureColumn,
        )
      ) {
        set("invalid", invalidMessage);
        return false;
      }
      const base = revision;
      let result: UpdateDashboardWidgetsResponse;
      try {
        result = await mutate({ updates, expectedRevision: base });
        if (
          result?.revision !== base + 1 ||
          !Number.isSafeInteger(result.visualRevision) ||
          (result.thumbnailPublicationId !== null &&
            typeof result.thumbnailPublicationId !== "string")
        )
          throw Error("The server did not confirm the dashboard revision.");
      } catch (error) {
        if (!current()) return false;
        if (
          error instanceof ApiError &&
          error.status === 409 &&
          (error.code === "revision_conflict" ||
            (typeof error.expectedRevision === "number" &&
              typeof error.currentRevision === "number"))
        ) {
          void client.invalidateQueries({
            queryKey: queryKeys.dashboards.list(scope),
          });
          return fail(conflictMessage, true);
        }
        if (
          !(error instanceof ApiError) ||
          error.status === 0 ||
          error.status >= 500
        ) {
          uncertain = submitted;
          if (!(await reconcile())) return false;
          if (isSaved(submitted)) return true;
        }
        throw error;
      }
      return await accept(submitted, base, result);
    } catch (error) {
      return fail(
        error instanceof Error
          ? error.message
          : "The dashboard could not be saved.",
      );
    }
  }
  function submit(exiting = false) {
    stop();
    if (active) return active;
    if (state.status === "conflict" || !current())
      return Promise.resolve(false);
    if (!exiting) set("saving");
    active = write().finally(() => {
      active = undefined;
      schedule();
    });
    return active;
  }
  function observe(
    snapshot: EditorSnapshot,
    serverRevision: number,
    suspend: boolean,
  ) {
    suspended = suspend;
    if (serverRevision !== revision && state.status !== "conflict")
      fail(conflictMessage, true);
    if (latest !== snapshot) {
      latest = snapshot;
      lastEdit = Date.now();
      if (state.status === "conflict") {
        // Keep subsequent local edits recoverable without rebasing a conflict.
        const stored = preserve();
        set("conflict", stored ? conflictMessage : storageMessage);
      } else if (recover())
        set(
          active
            ? "saving"
            : isSaved(latest) && !uncertain
              ? "saved"
              : "pending",
        );
    }
    schedule();
  }

  function flush() {
    if (leaving) return leaving;
    stop();
    const target = latest;
    const cached = current();
    if (
      !cached ||
      state.status === "conflict" ||
      state.status === "error" ||
      state.status === "invalid"
    )
      return Promise.resolve(null);
    if (!active && !uncertain && isSaved(target))
      return Promise.resolve(cached);
    if (client.getQueryData(writeKey)) return Promise.resolve(null);
    owner = crypto.randomUUID();
    client.setQueryData(writeKey, { owner, count: target.widgets.length });
    const warn = (event: BeforeUnloadEvent) => event.preventDefault();
    if (typeof window !== "undefined")
      window.addEventListener("beforeunload", warn);

    const run = async () => {
      if (active && !(await active)) return null;
      if (!owns() || latest !== target) return null;
      if ((!isSaved(target) || uncertain) && !(await submit(true))) return null;
      const saved = current();
      return owns() &&
        saved &&
        isSaved(target) &&
        latest === target &&
        saved.dashboard.revision === revision &&
        matchesSavedWidgets(target.widgets, saved.widgets)
        ? saved
        : null;
    };
    leaving = run()
      .then((saved) => {
        if (!saved && owns())
          report(state.error ?? "Check your local draft before editing again.");
        return saved;
      })
      .finally(() => {
        if (client.getQueryData<{ owner: string }>(writeKey)?.owner === owner)
          client.setQueryData(writeKey, null);
        if (typeof window !== "undefined")
          window.removeEventListener("beforeunload", warn);
        owner = undefined;
        leaving = undefined;
        schedule();
      });
    return leaving;
  }

  return {
    subscribe(notify: () => void) {
      listeners.add(notify);
      return () => {
        listeners.delete(notify);
      };
    },
    getState: () => state,
    mount() {
      mounted = true;
      if (recoveredDraft && !acknowledged && !recoverable) {
        const conflict = state.status === "conflict";
        if (preserve())
          set(
            conflict ? "conflict" : "pending",
            conflict ? conflictMessage : null,
          );
        else fail(storageMessage, conflict);
      }
      schedule();
      return () => {
        mounted = false;
        stop();
      };
    },
    observe,
    flush,
    canFlush: () =>
      state.status !== "conflict" &&
      state.status !== "invalid" &&
      state.status !== "error" &&
      latest.widgets.every(
        (w) =>
          !!trimWidgetText(w.title) &&
          !!trimWidgetText(w.groupByColumn) &&
          !!trimWidgetText(w.measureColumn),
      ),
    discard() {
      draft.clearOwn();
      recoverable = false;
      set(state.status, state.error);
    },
    retry() {
      if (active || state.status === "conflict") return;
      if (!recover()) return;
      if (isSaved(latest) && !uncertain) set("saved");
      else void submit();
    },
  };
}

export function useDashboardAutosave(options: Options) {
  const { adapter, cacheScope } = useSession();
  const client = useQueryClient();
  const { dashboardId, enabled, snapshot, serverRevision, suspend } = options;
  const { mutateAsync } = useUpdateDashboardWidgets(dashboardId);
  const [save] = useState(() =>
    createDashboardAutosave(
      options,
      client,
      cacheScope,
      adapter,
      mutateAsync,
      (message) => {
        showToast(notificationsStore, {
          tone: "error",
          title: "Dashboard save needs attention",
          message: createElement(
            "span",
            null,
            message,
            " ",
            createElement(
              Link,
              {
                to: "/dashboards/" + encodeURIComponent(dashboardId) + "/edit",
              },
              "Return to dashboard",
            ),
          ),
        });
      },
    ),
  );
  const state = useSyncExternalStore(
    save.subscribe,
    save.getState,
    save.getState,
  );
  useLayoutEffect(() => {
    if (enabled) return save.mount();
  }, [enabled, save]);
  useLayoutEffect(() => {
    if (enabled) save.observe(snapshot, serverRevision, suspend);
  }, [enabled, save, snapshot, serverRevision, suspend]);
  return {
    ...state,
    retry: save.retry,
    flush: save.flush,
    canFlush: save.canFlush,
    discard: save.discard,
  };
}
