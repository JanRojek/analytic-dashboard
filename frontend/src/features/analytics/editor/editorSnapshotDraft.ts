import type { EditorSnapshot } from "./editorState";

export interface SnapshotDraft {
  key: string;
  baseRevision: number;
  snapshot: EditorSnapshot;
  updatedAt?: number;
}

const historyPrefix = ":history:";
const resolvedSuffix = ":resolved";

export const skipSnapshotRecoveryState = "apertureSkipSnapshotRecovery";

export function snapshotDraftKey(scope: string, dashboardId: string) {
  return `${scope}:editor:${dashboardId}:snapshot-draft`;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}

function isWidget(value: unknown): boolean {
  if (!isRecord(value) || !isRecord(value.layout)) return false;

  const layout = value.layout;
  return (
    [
      value.id,
      value.dashboardId,
      value.type,
      value.title,
      value.groupByColumn,
      value.measureColumn,
      value.aggregation,
      value.createdAtUtc,
    ].every((item) => typeof item === "string") &&
    (value.datasetId === null || typeof value.datasetId === "string") &&
    [layout.x, layout.y, layout.width, layout.height].every((item) =>
      Number.isSafeInteger(item),
    ) &&
    (layout.x as number) >= 0 &&
    (layout.y as number) >= 0 &&
    (layout.width as number) > 0 &&
    (layout.height as number) > 0 &&
    (layout.x as number) + (layout.width as number) <= 24
  );
}

function readSnapshotDraft(key: string, legacy: boolean): SnapshotDraft | null {
  try {
    const raw = localStorage.getItem(key);
    if (!raw) return null;

    const value: unknown = JSON.parse(raw);
    if (
      !isRecord(value) ||
      (legacy
        ? value.version !== 1
        : value.version !== 2 || typeof value.recordId !== "string") ||
      !Number.isSafeInteger(value.baseRevision) ||
      (value.baseRevision as number) < 0 ||
      !isRecord(value.snapshot) ||
      !Array.isArray(value.snapshot.widgets) ||
      !value.snapshot.widgets.every(isWidget)
    ) {
      return null;
    }

    const snapshot = value.snapshot as unknown as EditorSnapshot;
    const ids = snapshot.widgets.map((widget) => widget.id);
    if (new Set(ids).size !== ids.length) return null;

    return {
      key,
      baseRevision: value.baseRevision as number,
      snapshot,
      updatedAt:
        typeof value.updatedAt === "number" ? value.updatedAt : undefined,
    };
  } catch {
    return null;
  }
}

export function readSnapshotDrafts(key: string) {
  const keys = [key];
  try {
    for (let index = 0; index < localStorage.length; index++) {
      const candidate = localStorage.key(index);
      if (
        candidate?.startsWith(key + historyPrefix) &&
        !candidate.endsWith(resolvedSuffix)
      )
        keys.push(candidate);
    }
    return keys.flatMap((candidate) => {
      const draft = readSnapshotDraft(candidate, candidate === key);
      return draft ? [draft] : [];
    });
  } catch {
    return [];
  }
}

// Earlier builds wrote the same marker for a confirmed PUT and a discarded
// copy. The marker alone does not prove that the source edits were saved.
export function removeObsoleteDraftMarkers(key: string) {
  try {
    const markers = [key + resolvedSuffix];
    for (let index = 0; index < localStorage.length; index++) {
      const candidate = localStorage.key(index);
      if (
        candidate?.startsWith(key + historyPrefix) &&
        candidate.endsWith(resolvedSuffix)
      )
        markers.push(candidate);
    }
    for (const marker of markers) localStorage.removeItem(marker);
  } catch {
    // Recovery must still work when the browser prevents marker cleanup.
  }
}

export function openSnapshotDraft(key: string) {
  const ownKey = `${key}${historyPrefix}${crypto.randomUUID()}`;
  let ownDraft: Pick<SnapshotDraft, "snapshot" | "baseRevision"> | undefined;

  return {
    save(snapshot: EditorSnapshot, baseRevision: number) {
      if (
        ownDraft?.snapshot === snapshot &&
        ownDraft.baseRevision === baseRevision &&
        localStorage.getItem(ownKey) !== null
      )
        return;

      localStorage.setItem(
        ownKey,
        JSON.stringify({
          version: 2,
          recordId: crypto.randomUUID(),
          snapshot,
          baseRevision,
          updatedAt: Date.now(),
        }),
      );
      ownDraft = { snapshot, baseRevision };
    },
    clearOwn() {
      if (!ownDraft) return;
      localStorage.removeItem(ownKey);
      ownDraft = undefined;
    },
  };
}
