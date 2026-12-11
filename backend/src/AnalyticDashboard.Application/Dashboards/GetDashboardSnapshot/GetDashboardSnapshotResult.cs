namespace AnalyticDashboard.Application.Dashboards.GetDashboardSnapshot;

public abstract record GetDashboardSnapshotResult
{
    public sealed record Success(
        Guid DashboardId,
        string Name,
        long Revision,
        long VisualRevision,
        Guid? ThumbnailPublicationId,
        IReadOnlyList<WidgetSnapshotItem> Widgets
    ) : GetDashboardSnapshotResult;

    public sealed record NotFound : GetDashboardSnapshotResult;
}
