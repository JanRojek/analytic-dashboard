import { useEffect, useRef, useState } from "react";
import { Skeleton } from "@mantine/core";
import { skipToken, useQuery, useQueryClient } from "@tanstack/react-query";
import { ImageOff, LayoutDashboard } from "lucide-react";

import type { ThumbnailWork } from "../thumbnails/thumbnailWork";
import { ApiError } from "../../../data/api";
import { queryKeys } from "../../../data/queryKeys";
import { useDashboardEditorState } from "../../dashboards/hooks";
import { useSession } from "../../../session/SessionContext";

export function DashboardThumbnail({
  dashboardId,
  widgetCount,
  visualRevision,
  publicationId,
}: {
  dashboardId: string;
  widgetCount: number;
  visualRevision: number;
  publicationId: string | null;
}) {
  const { cacheScope } = useSession();
  const { data: snapshot } = useDashboardEditorState(dashboardId, false);
  const { data: write } = useQuery<{ owner: string; count: number } | null>({
    queryKey: queryKeys.dashboards.writeWidgets(cacheScope, dashboardId),
    queryFn: skipToken,
  });
  const { data: work } = useQuery<ThumbnailWork | null>({
    queryKey: queryKeys.dashboards.thumbnailWork(cacheScope, dashboardId),
    queryFn: skipToken,
  });

  // While the list refreshes after autosave, prefer a newer confirmed revision.
  if (snapshot && snapshot.dashboard.visualRevision > visualRevision) {
    visualRevision = snapshot.dashboard.visualRevision;
    widgetCount = snapshot.widgets.length;
    publicationId = snapshot.dashboard.thumbnailPublicationId;
  }

  const sameRevision = work?.visualRevision === visualRevision;
  if (
    sameRevision &&
    work.published &&
    work.previousPublicationId === publicationId
  )
    publicationId = work.published;
  if (
    (write && (write.count > 0 || widgetCount > 0)) ||
    work?.pending ||
    (widgetCount > 0 &&
      sameRevision &&
      work.previousPublicationId === publicationId)
  ) {
    return (
      <div
        className="dashboard-thumbnail"
        data-thumbnail-state="loading"
        aria-busy="true"
      >
        <ThumbnailSkeleton />
      </div>
    );
  }

  if (widgetCount > 0 && publicationId) {
    return (
      <PublishedThumbnail
        key={JSON.stringify([cacheScope, dashboardId, publicationId])}
        immediate={sameRevision && work.published === publicationId}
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

function ThumbnailSkeleton() {
  return (
    <Skeleton
      className="dashboard-thumbnail-loading"
      radius={0}
      aria-hidden="true"
    />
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
  immediate,
  dashboardId,
  publicationId,
}: {
  dashboardId: string;
  publicationId: string;
  immediate: boolean;
}) {
  const { adapter, cacheScope } = useSession();
  const client = useQueryClient();
  const area = useRef<HTMLDivElement>(null);
  const image = useRef<HTMLImageElement>(null);
  const [priority, setPriority] = useState<RequestPriority>();
  const [decoded, setDecoded] = useState<{ blob: Blob; failed: boolean }>();
  const [showSkeleton, setShowSkeleton] = useState(immediate);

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
    const release = () => {
      if (disposed) return;
      disposed = true;
      node.removeAttribute("src");
      URL.revokeObjectURL(url);
    };
    node.src = url;
    void node.decode().then(
      () => {
        if (!disposed) setDecoded({ blob, failed: false });
      },
      () => {
        if (!disposed) {
          release();
          setDecoded({ blob, failed: true });
        }
      },
    );

    return release;
  }, [blob]);

  const status =
    result.isError || (blob && decoded?.blob === blob && decoded.failed)
      ? "unavailable"
      : blob && decoded?.blob === blob
        ? "ready"
        : "loading";

  useEffect(() => {
    if (status !== "loading" || !priority || showSkeleton) return;
    const timer = window.setTimeout(() => setShowSkeleton(true), 140);
    return () => window.clearTimeout(timer);
  }, [priority, status, showSkeleton]);

  return (
    <div
      ref={area}
      className="dashboard-thumbnail"
      data-thumbnail-state={status}
      aria-busy={(priority !== undefined && status === "loading") || undefined}
    >
      {status === "unavailable" && <PreviewUnavailable />}
      {status === "loading" && showSkeleton && <ThumbnailSkeleton />}
      {blob && (
        <img ref={image} alt="" decoding="async" hidden={status !== "ready"} />
      )}
    </div>
  );
}
