import type { DataAdapter, DataMode } from "./types";
import { createApiAdapter } from "./api";
import { demoAdapter } from "../mocks/adapter";
import { createDemoImportSessions } from "../mocks/importSessions";

export function getAdapter(mode: DataMode, signal: AbortSignal): DataAdapter {
  return mode === "demo"
    ? { ...demoAdapter, importSessions: createDemoImportSessions(signal) }
    : createApiAdapter(signal);
}
