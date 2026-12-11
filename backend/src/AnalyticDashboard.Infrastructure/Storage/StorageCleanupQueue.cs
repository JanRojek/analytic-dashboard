using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Infrastructure.Storage;

public sealed class StorageCleanupQueue : IStorageCleanupQueue
{
    private readonly AppDbContext _dbContext;

    public StorageCleanupQueue(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    internal static void StageThumbnailDeletion(AppDbContext context, Dashboard dashboard)
    {
        if (dashboard.ThumbnailPublicationId is { } publicationId)
        {
            context.StorageCleanupJobs.Add(
                StorageCleanupJob.ForDashboardThumbnail(dashboard.Id, dashboard.OwnerId, publicationId)
            );
        }
    }

    internal static void InvalidateDashboardThumbnail(AppDbContext context, Dashboard dashboard)
    {
        StageThumbnailDeletion(context, dashboard);
        dashboard.AdvanceVisualRevision();
    }

    public void EnqueueDatasetDeletion(Guid datasetId)
    {
        var job = new StorageCleanupJob(datasetId);

        _dbContext.StorageCleanupJobs.Add(job);
    }
}
