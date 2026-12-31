import { ApiError } from "../../data/api";

export function dashboardDialogMessage(error: Error) {
  if (error instanceof ApiError && error.status === 404)
    return "This dashboard is no longer available.";
  if (error instanceof ApiError && error.status === 400) return error.message;
  return "Try again.";
}
