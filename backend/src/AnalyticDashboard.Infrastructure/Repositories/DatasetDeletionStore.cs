using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.EntityFrameworkCore;

namespace AnalyticDashboard.Infrastructure.Repositories;

public sealed class DatasetDeletionStore : IDatasetDeletionStore
{
    private readonly AppDbContext _dbContext;
    private readonly IStorageCleanupQueue _cleanupQueue;
    private readonly IOwnerWriteTransactionFactory _transactionFactory;
    private readonly TimeProvider _timeProvider;

    public DatasetDeletionStore(
        AppDbContext dbContext,
        IStorageCleanupQueue cleanupQueue,
        IOwnerWriteTransactionFactory transactionFactory,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext;
        _cleanupQueue = cleanupQueue;
        _transactionFactory = transactionFactory;
        _timeProvider = timeProvider;
    }

    public async Task<DatasetDeletionOutcome> DeleteAsync(
        Guid datasetId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            ownerId,
            cancellationToken
        );

        var dataset = await _dbContext.Datasets
            .Where(dataset =>
                dataset.Id == datasetId
                && dataset.OwnerId == ownerId
            )
            .SingleOrDefaultAsync(cancellationToken);

        if (dataset is null)
        {
            return DatasetDeletionOutcome.NotFound;
        }

        var hasActiveImport = await _dbContext.ImportJobs
            .AnyAsync(
                job =>
                    (
                        job.Status == ImportJobStatus.Pending
                        || job.Status == ImportJobStatus.Running
                    )
                    && _dbContext.DatasetVersions.Any(version =>
                        version.Id == job.DatasetVersionId
                        && version.DatasetId == datasetId
                    ),
                cancellationToken
            );

        if (hasActiveImport)
        {
            return DatasetDeletionOutcome.ImportInProgress;
        }

        var widgets = await _dbContext.Widgets
            .Where(widget => widget.DatasetId == datasetId)
            .OrderBy(widget => widget.Id)
            .ToListAsync(cancellationToken);

        var dashboardIds = widgets
            .Select(widget => widget.DashboardId)
            .Distinct()
            .ToArray();

        var dashboards = await _dbContext.Dashboards
            .Where(dashboard => dashboardIds.Contains(dashboard.Id))
            .OrderBy(dashboard => dashboard.Id)
            .ToListAsync(cancellationToken);

        foreach (var widget in widgets)
        {
            widget.DetachDataset();
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var dashboard in dashboards)
        {
            dashboard.MarkUpdated(nowUtc);
            dashboard.AdvanceRevision();
            StorageCleanupQueue.InvalidateDashboardThumbnail(_dbContext, dashboard);
        }

        _cleanupQueue.EnqueueDatasetDeletion(datasetId);

        // A failed job is deleted by cascade. Keep its temporary bytes accounted for
        // until the storage cleanup actually removes the retired file.
        var retired = await _dbContext.ValidatedImportArtifacts
            .Where(item => item.DatasetId == datasetId && item.OwnerId == ownerId
                && item.State == ValidatedImportArtifactState.Retired && item.JobId != null)
            .ToListAsync(cancellationToken);
        foreach (var artifact in retired)
        {
            artifact.DetachRetiredJob();
        }

        if (retired.Count != 0)
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        _dbContext.Datasets.Remove(dataset);

        await _dbContext.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return DatasetDeletionOutcome.Deleted;
    }
}
