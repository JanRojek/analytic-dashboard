import { Skeleton } from "@mantine/core";

export function LoadingState({
  label = "Loading your workspace…",
}: {
  label?: string;
}) {
  return (
    <div className="loading-state" role="status" aria-label={label}>
      <Skeleton height={22} width="30%" mb={24} />
      <Skeleton height={110} mb={16} />
      <Skeleton height={180} />
      <span className="sr-only">{label}</span>
    </div>
  );
}
