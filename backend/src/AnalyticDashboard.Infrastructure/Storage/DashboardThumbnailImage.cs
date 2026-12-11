namespace AnalyticDashboard.Infrastructure.Storage;

public sealed record DashboardThumbnailImage(Guid PublicationId, byte[] Bytes);
