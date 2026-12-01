using AnalyticDashboard.Domain.Analytics;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Api.Contracts.Dashboards;

public sealed record WidgetSnapshotResponse(
    Guid Id,
    Guid? DatasetId,
    WidgetType Type,
    string Title,
    string GroupByColumn,
    string MeasureColumn,
    AggregationType Aggregation,
    WidgetSnapshotLayoutResponse Layout,
    DateTime CreatedAtUtc
);
