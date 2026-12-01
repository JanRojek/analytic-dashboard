namespace AnalyticDashboard.Api.Contracts.Dashboards;

public sealed record GetDashboardSnapshotResponse(
    Guid DashboardId,
    string Name,
    long Revision,
    IReadOnlyList<WidgetSnapshotResponse> Widgets
);
