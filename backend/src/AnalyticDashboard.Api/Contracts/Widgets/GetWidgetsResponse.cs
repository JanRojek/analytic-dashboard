using AnalyticDashboard.Domain.Analytics;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Api.Contracts.Widgets;

public sealed record GetWidgetsResponse(
    Guid Id,
    Guid DashboardId,
    Guid? DatasetId,
    WidgetType Type,
    string Title,
    string GroupByColumn,
    string MeasureColumn,
    AggregationType Aggregation,
    WidgetLayoutResponse Layout,
    DateTime CreatedAtUtc
);
