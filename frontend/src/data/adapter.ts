import type { DataAdapter, DataMode } from "./types";
import { createApiAdapter } from "./api";
import { demoAdapter } from "../mocks/adapter";

export function getAdapter(mode: DataMode, signal: AbortSignal): DataAdapter {
  return mode === "demo" ? demoAdapter : createApiAdapter(signal);
}
