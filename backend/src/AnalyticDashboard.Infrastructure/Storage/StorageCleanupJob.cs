namespace AnalyticDashboard.Infrastructure.Storage;

public sealed class StorageCleanupJob
{
    public Guid Id { get; private set; }

    public Guid? DatasetId { get; private set; }
    public Guid? DashboardId { get; private set; }
    public Guid? OwnerId { get; private set; }
    public Guid? ThumbnailPublicationId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime NextAttemptAtUtc { get; private set; }

    public int AttemptCount { get; private set; }

    public StorageCleanupJob(Guid datasetId)
    {
        if (datasetId == Guid.Empty)
        {
            throw new ArgumentException(
                "DatasetId cannot be empty.",
                nameof(datasetId)
            );
        }

        Id = Guid.NewGuid();
        DatasetId = datasetId;
        CreatedAtUtc = DateTime.UtcNow;
        NextAttemptAtUtc = CreatedAtUtc;
    }

    private StorageCleanupJob() {}

    public static StorageCleanupJob ForDashboardThumbnail(
        Guid dashboardId,
        Guid ownerId,
        Guid publicationId)
    {
        var now = DateTime.UtcNow;
        return new StorageCleanupJob
        {
            Id = Guid.NewGuid(),
            DashboardId = dashboardId,
            OwnerId = ownerId,
            ThumbnailPublicationId = publicationId,
            CreatedAtUtc = now,
            NextAttemptAtUtc = now
        };
    }

    public void ScheduleRetry(TimeSpan delay)
    {
        if (delay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delay));
        }

        AttemptCount++;
        NextAttemptAtUtc = DateTime.UtcNow.Add(delay);
    }
}
