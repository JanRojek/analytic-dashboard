namespace AnalyticDashboard.Application.Widgets.UpdateDashboardWidgets;

public abstract record UpdateDashboardWidgetsResult
{
    public sealed record Success(
        long CurrentRevision,
        long VisualRevision,
        Guid? ThumbnailPublicationId
    ) : UpdateDashboardWidgetsResult;

    public sealed record DashboardNotFound : UpdateDashboardWidgetsResult;

    public sealed record InvalidWidgetSet(string Message) : UpdateDashboardWidgetsResult;

    public sealed record InvalidConfiguration(IReadOnlyList<WidgetConfigurationError> Errors)
        : UpdateDashboardWidgetsResult;

    public sealed record DatasetNotFound : UpdateDashboardWidgetsResult;

    public sealed record RevisionConflict(long ExpectedRevision, long CurrentRevision) : UpdateDashboardWidgetsResult;

    public sealed record LayoutCollision(IReadOnlyList<WidgetCollision> Collisions) : UpdateDashboardWidgetsResult;
}
