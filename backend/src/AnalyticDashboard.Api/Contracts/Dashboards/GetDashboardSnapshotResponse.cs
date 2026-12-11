namespace AnalyticDashboard.Api.Contracts.Dashboards;

public sealed record GetDashboardSnapshotResponse(
    Guid DashboardId,
    string Name,
    long Revision,
    long VisualRevision,
    Guid? ThumbnailPublicationId,
    IReadOnlyList<WidgetSnapshotResponse> Widgets
);
