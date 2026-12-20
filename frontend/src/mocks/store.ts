import { createSeed } from "./seed.ts";
import type { DemoState, StoredDataset } from "./seed.ts";

export const DEMO_STORAGE_KEY = "aperture.demo.v2";
export interface StorageLike {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
}

export function readDemoState(storage: StorageLike = localStorage): DemoState {
  let saved: string | null;
  try {
    saved = storage.getItem(DEMO_STORAGE_KEY);
  } catch {
    throw new Error(
      "Browser storage is unavailable. Allow site storage to open the demo workspace.",
    );
  }
  if (!saved) return createSeed();
  try {
    const state = JSON.parse(saved) as DemoState;
    if (
      state.version !== 2 ||
      !Array.isArray(state.datasets) ||
      !Array.isArray(state.widgets) ||
      !Array.isArray(state.dashboards) ||
      !state.recipes
    )
      throw new Error("Invalid workspace");
    if (
      state.datasets.some(
        (item) =>
          !item.dataset?.id ||
          !Array.isArray(item.rows) ||
          !Array.isArray(item.columns),
      )
    )
      throw new Error("Invalid datasets");

    for (const dataset of state.datasets) {
      // Older demo saves only supported importing CSV.
      if (dataset.sourceFormat === undefined) {
        dataset.sourceFormat =
          !dataset.datasetType && dataset.dataset.currentVersion ? "CSV" : null;
      }
    }

    for (const dashboard of state.dashboards) {
      if (!Number.isSafeInteger(dashboard.revision) || dashboard.revision < 0) {
        dashboard.revision = 0;
      }
    }

    return state;
  } catch {
    throw new Error(
      "Saved demo data could not be read. Clear this site’s demo storage to start a fresh workspace.",
    );
  }
}

/** Commit only after serialization and persistence succeed; a failed save never changes the old workspace. */
export function mutateDemoState<T>(
  change: (state: DemoState) => T,
  storage: StorageLike = localStorage,
): T {
  const next = readDemoState(storage);
  const result = change(next);
  try {
    storage.setItem(DEMO_STORAGE_KEY, JSON.stringify(next));
  } catch {
    throw new Error(
      "Your browser could not save this change. Storage may be full or disabled; your previous workspace is unchanged.",
    );
  }
  return result;
}

export function requireDataset(
  state: DemoState,
  datasetId: string,
): StoredDataset {
  const found = state.datasets.find((item) => item.dataset.id === datasetId);
  if (!found) throw new Error("This dataset was not found.");
  return found;
}

export function requireDashboard(state: DemoState, dashboardId: string) {
  const dashboard = state.dashboards.find((item) => item.id === dashboardId);
  if (!dashboard) throw new Error("This dashboard was not found.");
  return dashboard;
}

export function normalizedName(name: string, maximum = 100): string {
  const normalized = name.trim();
  if (!normalized) throw new Error("Enter a name to continue.");
  if ([...normalized].length > maximum)
    throw new Error(`Keep the name within ${maximum} characters.`);
  return normalized;
}
