namespace AnalyticDashboard.Api.Contracts.Dashboards;

public sealed record GetDashboardByIdResponse(
    Guid Id,
    string Name,
    long Revision,
    DateTime CreatedAtUtc,
    DateTime? LastUpdatedAtUtc,
    int WidgetCount,
    IReadOnlyList<DashboardDatasetResponse> Datasets
);
