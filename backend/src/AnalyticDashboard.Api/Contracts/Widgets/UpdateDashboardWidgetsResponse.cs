namespace AnalyticDashboard.Api.Contracts.Widgets;

public sealed record UpdateDashboardWidgetsResponse(
    long Revision,
    long VisualRevision,
    Guid? ThumbnailPublicationId
);
