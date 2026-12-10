namespace AnalyticDashboard.Application.Dashboards.GetDashboards;

public sealed record GetDashboardsItem(
    Guid Id,
    string Name,
    DateTime CreatedAtUtc,
    DateTime? LastUpdatedAtUtc,
    int WidgetCount,
    IReadOnlyList<DashboardThumbnailWidget> ThumbnailWidgets
);
