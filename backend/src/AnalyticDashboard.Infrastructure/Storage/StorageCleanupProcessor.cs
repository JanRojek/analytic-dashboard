using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Domain.Entities;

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
        return await ProcessStorageJobAsync(cancellationToken)
            || (await ProcessArtifactBatchAsync(null, 1, cancellationToken)).Removed;
    }

    internal async Task<bool> ProcessStorageJobAsync(CancellationToken cancellationToken)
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
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                await _namespaceCloser.CloseNamespaceAsync(datasetId, deadline.Token);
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

    internal async Task<(Guid? Cursor, bool Removed)> ProcessArtifactBatchAsync(
        Guid? after,
        int batchSize,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var query = _dbContext.ValidatedImportArtifacts.AsNoTracking()
            .Where(item => item.State == ValidatedImportArtifactState.Retired
                || item.State == ValidatedImportArtifactState.Reserved && item.ReservationExpiresAtUtc <= now);
        if (after is { } cursor)
        {
            query = query.Where(item => item.Id.CompareTo(cursor) > 0);
        }

        var candidates = await query.OrderBy(item => item.Id)
            .Select(item => new { item.Id, item.OwnerId })
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        var removed = false;
        foreach (var candidate in candidates)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                removed |= await _localStorage.TryWithStagingCleanupLeaseAsync(candidate.Id,
                    (path, ct) => DeleteArtifactAsync(candidate.Id, candidate.OwnerId, path, now, ct),
                    deadline.Token);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // The row remains eligible for the next cleanup pass, including after a partial deletion.
                _logger.LogWarning(exception, "Could not clean up validated artifact {ArtifactId}.", candidate.Id);
            }
        }

        // The worker advances even past busy or failing files. At the end it wraps around.
        return (candidates.Count == batchSize ? candidates[^1].Id : null, removed);
    }

    private async Task<bool> DeleteArtifactAsync(
        Guid id,
        Guid ownerId,
        string stagedPath,
        DateTime now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await new OwnerWriteTransactionFactory(_dbContext)
            .BeginAsync(ownerId, cancellationToken);
        var artifact = await _dbContext.ValidatedImportArtifacts.AsNoTracking().SingleOrDefaultAsync(
            item => item.Id == id && item.OwnerId == ownerId, cancellationToken);
        if (artifact is null || (artifact.State != ValidatedImportArtifactState.Retired
            && (artifact.State != ValidatedImportArtifactState.Reserved || artifact.ReservationExpiresAtUtc > now)))
        {
            return false;
        }

        if (await _dbContext.DatasetVersions.AnyAsync(version => version.StorageKey == artifact.StorageKey,
                cancellationToken)
            || artifact.JobId is { } jobId && await _dbContext.ImportJobs.AnyAsync(
                job => job.Id == jobId && job.Status != ImportJobStatus.Failed, cancellationToken))
        {
            return false;
        }

        // The staging lease and owner transaction fence writers. The exclusive namespace
        // lock fences readers, including an old attempt still unwinding after lease loss.
        _localStorage.DeleteWorkspace(id, cancellationToken);
        await _localStorage.DeleteRetiredArtifactAsync(
            artifact.DatasetId, artifact.StorageKey, stagedPath, cancellationToken);
        _logger.LogDebug("Retired artifact {ArtifactId} files removed.", id);
        await _dbContext.ValidatedImportArtifacts
            .Where(item => item.Id == id && item.State == artifact.State)
            .ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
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
