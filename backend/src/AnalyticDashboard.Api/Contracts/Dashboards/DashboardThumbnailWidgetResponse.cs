using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Api.Contracts.Dashboards;

public sealed record DashboardThumbnailWidgetResponse(
    WidgetType Type,
    int X,
    int Y,
    int Width,
    int Height
);
