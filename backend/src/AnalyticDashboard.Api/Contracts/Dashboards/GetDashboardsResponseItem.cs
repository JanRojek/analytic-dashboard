namespace AnalyticDashboard.Api.Contracts.Dashboards;

public sealed record GetDashboardsResponseItem(
    Guid Id,
    string Name,
    DateTime CreatedAtUtc,
    DateTime? LastUpdatedAtUtc,
    int WidgetCount,
    IReadOnlyList<DashboardThumbnailWidgetResponse> ThumbnailWidgets
);
