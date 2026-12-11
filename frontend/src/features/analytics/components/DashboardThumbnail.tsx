import { useEffect, useRef, useState } from "react";
import { Skeleton } from "@mantine/core";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { ImageOff, LayoutDashboard } from "lucide-react";

import { ApiError } from "../../../data/api";
import { queryKeys } from "../../../data/queryKeys";
import { useSession } from "../../../session/SessionContext";

export function DashboardThumbnail({
  dashboardId,
  widgetCount,
  publicationId,
}: {
  dashboardId: string;
  widgetCount: number;
  publicationId: string | null;
}) {
  const { cacheScope } = useSession();

  if (widgetCount > 0 && publicationId) {
    return (
      <PublishedThumbnail
        key={JSON.stringify([cacheScope, dashboardId, publicationId])}
        dashboardId={dashboardId}
        publicationId={publicationId}
      />
    );
  }

  return (
    <div className="dashboard-thumbnail">
      {widgetCount === 0 ? (
        <>
          <LayoutDashboard size={28} strokeWidth={1.75} aria-hidden="true" />
          <span>Empty dashboard</span>
        </>
      ) : (
        <PreviewUnavailable />
      )}
    </div>
  );
}

function PreviewUnavailable() {
  return (
    <>
      <ImageOff size={28} strokeWidth={1.75} aria-hidden="true" />
      <span>Preview unavailable</span>
    </>
  );
}

function PublishedThumbnail({
  dashboardId,
  publicationId,
}: {
  dashboardId: string;
  publicationId: string;
}) {
  const { adapter, cacheScope } = useSession();
  const client = useQueryClient();
  const area = useRef<HTMLDivElement>(null);
  const image = useRef<HTMLImageElement>(null);
  const [priority, setPriority] = useState<RequestPriority>();
  const [decoded, setDecoded] = useState<{ blob: Blob; failed: boolean }>();
  const [showSkeleton, setShowSkeleton] = useState(false);

  useEffect(() => {
    const node = area.current;
    if (!node) return;
    if (typeof IntersectionObserver !== "function") {
      const frame = requestAnimationFrame(() => setPriority("auto"));
      return () => cancelAnimationFrame(frame);
    }

    const observer = new IntersectionObserver(
      ([entry]) => {
        if (!entry.isIntersecting) return;
        const { top, bottom } = entry.boundingClientRect;
        const firstRow = node
          .closest(".dashboard-card-grid")
          ?.querySelector(".dashboard-thumbnail")
          ?.getBoundingClientRect().top;
        const visible = bottom > 0 && top < window.innerHeight;
        setPriority(!visible ? "low" : top === firstRow ? "high" : "auto");
        observer.disconnect();
      },
      { rootMargin: "160px 0px" },
    );
    observer.observe(node);
    return () => observer.disconnect();
  }, []);

  const result = useQuery({
    queryKey: queryKeys.dashboards.thumbnail(
      cacheScope,
      dashboardId,
      publicationId,
    ),
    queryFn: async ({ signal }) => {
      const missing = queryKeys.dashboards.missingThumbnail(
        cacheScope,
        dashboardId,
        publicationId,
      );
      try {
        const blob = await adapter.getDashboardThumbnail(
          dashboardId,
          publicationId,
          { signal, priority },
        );
        signal.throwIfAborted();
        client.removeQueries({ queryKey: missing, exact: true });
        return blob;
      } catch (error) {
        if (
          !signal.aborted &&
          error instanceof ApiError &&
          error.status === 404
        )
          client.setQueryData(missing, true);
        throw error;
      }
    },
    enabled: priority !== undefined,
    gcTime: 0,
    staleTime: 0,
    refetchOnMount: "always",
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
    networkMode: "always",
    retry: false,
  });

  // Even an image cached by TanStack Query must pass HTTP revalidation on mount.
  const blob =
    result.isFetchedAfterMount && !result.isFetching && !result.isError
      ? result.data
      : undefined;

  useEffect(() => {
    const node = image.current;
    if (!node || !blob) return;

    const url = URL.createObjectURL(blob);
    let disposed = false;
    node.src = url;
    void node.decode().then(
      () => {
        if (!disposed) setDecoded({ blob, failed: false });
      },
      () => {
        if (!disposed) setDecoded({ blob, failed: true });
      },
    );

    return () => {
      disposed = true;
      node.removeAttribute("src");
      URL.revokeObjectURL(url);
    };
  }, [blob]);

  const status =
    result.isError || (blob && decoded?.blob === blob && decoded.failed)
      ? "unavailable"
      : blob && decoded?.blob === blob
        ? "ready"
        : "loading";

  useEffect(() => {
    if (status !== "loading" || !priority) return;
    const timer = window.setTimeout(() => setShowSkeleton(true), 140);
    return () => window.clearTimeout(timer);
  }, [priority, status]);

  return (
    <div
      ref={area}
      className="dashboard-thumbnail"
      data-thumbnail-state={status}
      aria-busy={(priority !== undefined && status === "loading") || undefined}
    >
      {status === "unavailable" && <PreviewUnavailable />}
      {status === "loading" && showSkeleton && (
        <Skeleton
          className="dashboard-thumbnail-loading"
          radius={0}
          aria-hidden="true"
        />
      )}
      {blob && (
        <img ref={image} alt="" decoding="async" hidden={status !== "ready"} />
      )}
    </div>
  );
}
