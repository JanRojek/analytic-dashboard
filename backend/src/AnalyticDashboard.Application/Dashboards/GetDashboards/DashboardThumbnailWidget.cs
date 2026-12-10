using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Dashboards.GetDashboards;

public sealed record DashboardThumbnailWidget(
    WidgetType Type,
    int X,
    int Y,
    int Width,
    int Height
);
