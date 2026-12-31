import { useLayoutEffect, useRef } from "react";

import { Chart } from "../../../components/Chart";
import { ErrorState } from "../../../components/feedback/ErrorState";
import { Icon } from "../../../components/Icon";
import type { Widget } from "../../../data/types";

import { useChartData } from "../hooks";
import { renderedChartResults } from "../thumbnails/thumbnailSource";

export function WidgetChart({
  widget,
  compact = false,
  fillHeight = false,
}: {
  widget: Widget;
  compact?: boolean;
  fillHeight?: boolean;
}) {
  const config = {
    groupByColumn: widget.groupByColumn,
    measureColumn: widget.measureColumn,
    aggregation: widget.aggregation,
  };

  const data = useChartData(
    widget.datasetId ?? "",
    config,
    Boolean(widget.datasetId),
  );

  const resultMarker = useRef<HTMLSpanElement>(null);
  useLayoutEffect(() => {
    const marker = resultMarker.current;
    if (!marker || !data.data || !data.isSuccess) return;
    renderedChartResults.set(marker, data.data);
    return () => {
      renderedChartResults.delete(marker);
    };
  }, [data.data, data.isSuccess]);

  if (!widget.datasetId) {
    return (
      <div className="widget-loading" role="status">
        <Icon name="data" size={compact ? 16 : 24} />
        <strong>Source removed</strong>
        {!compact && (
          <span>
            The dataset was deleted. This chart's settings and layout are
            preserved.
          </span>
        )}
      </div>
    );
  }

  if (data.isPending)
    return (
      <div className="widget-loading" role="status">
        Loading chart…
      </div>
    );

  if (data.isError)
    return compact ? (
      <div className="widget-loading">Chart unavailable</div>
    ) : (
      <ErrorState error={data.error} retry={() => data.refetch()} />
    );

  return (
    <>
      <span ref={resultMarker} hidden data-thumbnail-result />
      <Chart
        type={widget.type}
        items={data.data}
        title={widget.title}
        compact={compact}
        fillHeight={fillHeight}
        aggregation={widget.aggregation}
      />
    </>
  );
}
