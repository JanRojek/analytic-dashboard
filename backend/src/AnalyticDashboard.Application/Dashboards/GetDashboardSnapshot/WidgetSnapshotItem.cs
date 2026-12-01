using AnalyticDashboard.Domain.Analytics;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Dashboards.GetDashboardSnapshot;

public sealed record WidgetSnapshotItem(
    Guid Id,
    Guid? DatasetId,
    WidgetType Type,
    string Title,
    string GroupByColumn,
    string MeasureColumn,
    AggregationType Aggregation,
    WidgetLayoutSnapshot Layout,
    DateTime CreatedAtUtc
);
