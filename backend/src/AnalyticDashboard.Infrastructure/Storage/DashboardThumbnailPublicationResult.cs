namespace AnalyticDashboard.Infrastructure.Storage;

public abstract record DashboardThumbnailPublicationResult
{
    public sealed record Published(Guid PublicationId) : DashboardThumbnailPublicationResult;
    public sealed record NotFound : DashboardThumbnailPublicationResult;
    public sealed record Conflict : DashboardThumbnailPublicationResult;
}
