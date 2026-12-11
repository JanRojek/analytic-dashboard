using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AnalyticDashboard.Infrastructure.Storage;

public sealed class StorageCleanupProcessor
{
    private readonly AppDbContext _dbContext;
    private readonly IFileStorage _fileStorage;
    private readonly IStorageNamespaceCloser _namespaceCloser;
    private readonly ILogger<StorageCleanupProcessor> _logger;
    private readonly LocalFileStorage _localStorage;

    public StorageCleanupProcessor(
        AppDbContext dbContext,
        IFileStorage fileStorage,
        IStorageNamespaceCloser namespaceCloser,
        ILogger<StorageCleanupProcessor> logger,
        LocalFileStorage localStorage)
    {
        _dbContext = dbContext;
        _fileStorage = fileStorage;
        _namespaceCloser = namespaceCloser;
        _logger = logger;
        _localStorage = localStorage;
    }

    public async Task<bool> ProcessNextAsync(
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;

        var job = await _dbContext.StorageCleanupJobs
            .AsNoTracking()
            .Where(job => job.NextAttemptAtUtc <= now)
            .OrderBy(job => job.NextAttemptAtUtc)
            .ThenBy(job => job.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (job is null)
        {
            return false;
        }

        try
        {
            if (job.DatasetId is { } datasetId)
            {
                await _namespaceCloser.CloseNamespaceAsync(datasetId, cancellationToken);
                await _fileStorage.DeleteDirectoryAsync($"datasets/{datasetId:N}", cancellationToken);
            }
            else
            {
                await DeleteThumbnailAsync(job, cancellationToken);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var exponent = Math.Min(job.AttemptCount, 6);
            var delay = TimeSpan.FromSeconds(30 * (1 << exponent));

            job.ScheduleRetry(delay);

            await _dbContext.StorageCleanupJobs
                .Where(item => item.Id == job.Id)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(item => item.AttemptCount, job.AttemptCount)
                        .SetProperty(item => item.NextAttemptAtUtc, job.NextAttemptAtUtc),
                    cancellationToken
                );

            _logger.LogWarning(
                exception,
                "Storage cleanup {CleanupJobId} failed. Attempt {AttemptCount}.",
                job.Id,
                job.AttemptCount
            );

            return true;
        }

        await _dbContext.StorageCleanupJobs
            .Where(item => item.Id == job.Id)
            .ExecuteDeleteAsync(cancellationToken);

        _logger.LogInformation("Storage cleanup {CleanupJobId} completed.", job.Id);

        return true;
    }

    private async Task DeleteThumbnailAsync(StorageCleanupJob job, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        await using var guard = await _localStorage.AcquireThumbnailLockAsync(job.DashboardId!.Value, deadline.Token);

        // A previous publisher can have released its file lock while PostgreSQL
        // is still resolving COMMIT. The owner lock fences that transaction.
        await using (await new OwnerWriteTransactionFactory(_dbContext)
            .BeginAsync(job.OwnerId!.Value, deadline.Token))
        {
            var deletable = await _dbContext.StorageCleanupJobs
                .AnyAsync(item => item.Id == job.Id, deadline.Token)
                && !await _dbContext.Dashboards.AnyAsync(
                    dashboard => dashboard.Id == job.DashboardId
                        && dashboard.ThumbnailPublicationId == job.ThumbnailPublicationId,
                    deadline.Token
                );
            if (!deletable)
            {
                return;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        _localStorage.DeleteThumbnail(job.DashboardId!.Value, job.ThumbnailPublicationId!.Value);
    }
}
