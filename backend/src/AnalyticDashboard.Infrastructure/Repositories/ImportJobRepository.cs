using System.Data;

using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Storage;
using AnalyticDashboard.Infrastructure.Services.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.Infrastructure.Repositories;

public sealed class ImportJobRepository : IImportJobRepository
{
    private readonly AppDbContext _dbContext;
    private readonly IOwnerWriteTransactionFactory _transactionFactory;
    private readonly ImportJobOptions _options;
    private readonly ILogger<ImportJobRepository> _logger;

    public ImportJobRepository(
        AppDbContext dbContext,
        IOwnerWriteTransactionFactory transactionFactory,
        IOptions<ImportJobOptions> options,
        ILogger<ImportJobRepository> logger)
    {
        _dbContext = dbContext;
        _transactionFactory = transactionFactory;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<ImportJobWorkItem?> ClaimNextPendingAsync(
        CancellationToken cancellationToken)
    {
        var skippedOwners = new List<Guid>();
        var runningOwners =
            from runningJob in _dbContext.ImportJobs
            join runningVersion in _dbContext.DatasetVersions on runningJob.DatasetVersionId equals runningVersion.Id
            join runningDataset in _dbContext.Datasets on runningVersion.DatasetId equals runningDataset.Id
            where runningJob.Status == ImportJobStatus.Running
            select runningDataset.OwnerId;

        while (true)
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken
            );

            var owners = await (
                from pendingJob in _dbContext.ImportJobs.AsNoTracking()
                join pendingVersion in _dbContext.DatasetVersions on pendingJob.DatasetVersionId equals pendingVersion.Id
                join pendingDataset in _dbContext.Datasets on pendingVersion.DatasetId equals pendingDataset.Id
                where pendingJob.Status == ImportJobStatus.Pending
                    && pendingJob.AttemptNumber < _options.MaxAttempts
                    && !skippedOwners.Contains(pendingDataset.OwnerId)
                    && !runningOwners.Contains(pendingDataset.OwnerId)
                orderby pendingJob.CreatedAtUtc, pendingJob.Id
                select pendingDataset.OwnerId
            ).Take(1).ToListAsync(cancellationToken);

            if (owners.Count == 0)
            {
                return null;
            }

            var ownerId = owners[0];
            skippedOwners.Add(ownerId);

            if (!await OwnerAdvisoryLock.TryAcquireAsync(_dbContext, ownerId, cancellationToken))
            {
                continue;
            }

            var claimedJobs = await _dbContext.ImportJobs
                .FromSqlInterpolated($"""
                    WITH candidate_job AS MATERIALIZED (
                        SELECT pending_job."Id"
                        FROM import_jobs AS pending_job
                        JOIN dataset_versions AS version ON version."Id" = pending_job."DatasetVersionId"
                        JOIN datasets AS dataset ON dataset."Id" = version."DatasetId"
                        WHERE pending_job."Status" = {ImportJobStatus.Pending.ToString()}
                          AND pending_job."AttemptNumber" < {_options.MaxAttempts}
                          AND dataset."OwnerId" = {ownerId}
                          AND NOT EXISTS (
                              SELECT 1
                              FROM import_jobs AS running_job
                              JOIN dataset_versions AS running_version ON running_version."Id" = running_job."DatasetVersionId"
                              JOIN datasets AS running_dataset ON running_dataset."Id" = running_version."DatasetId"
                              WHERE running_job."Status" = {ImportJobStatus.Running.ToString()}
                                AND running_dataset."OwnerId" = {ownerId}
                          )
                        ORDER BY pending_job."CreatedAtUtc", pending_job."Id"
                        LIMIT 1
                        FOR UPDATE OF pending_job SKIP LOCKED
                    )
                    UPDATE import_jobs AS job
                    SET "Status" = {ImportJobStatus.Running.ToString()},
                        "StartedAtUtc" = clock_timestamp(),
                        "LeaseExpiresAtUtc" = clock_timestamp() + {_options.LeaseDuration},
                        "CompletedAtUtc" = NULL,
                        "ErrorMessage" = NULL,
                        "AttemptNumber" = job."AttemptNumber" + 1
                    FROM candidate_job AS candidate
                    WHERE job."Id" = candidate."Id"
                      AND job."Status" = {ImportJobStatus.Pending.ToString()}
                      AND job."AttemptNumber" < {_options.MaxAttempts}
                    RETURNING job.*
                    """)
                .AsNoTracking()
                .ToListAsync(cancellationToken);

            var job = claimedJobs.SingleOrDefault();
            if (job is null)
            {
                continue;
            }

            var trackedJob = _dbContext.ImportJobs.Local.SingleOrDefault(item => item.Id == job.Id);
            if (trackedJob is null)
            {
                _dbContext.ImportJobs.Attach(job);
            }
            else
            {
                await _dbContext.Entry(trackedJob).ReloadAsync(cancellationToken);
                job = trackedJob;
            }

            var version = await _dbContext.DatasetVersions.SingleAsync(
                version => version.Id == job.DatasetVersionId,
                cancellationToken
            );
            var dataset = await _dbContext.Datasets.SingleAsync(
                dataset => dataset.Id == version.DatasetId,
                cancellationToken
            );

            await transaction.CommitAsync(cancellationToken);

            return new ImportJobWorkItem(
                job,
                version,
                dataset,
                job.AttemptNumber
            );
        }
    }

    public async Task<ImportJobCompletionOutcome> CompleteAsync(
        ImportJobWorkItem workItem,
        ImportArtifact artifact,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            workItem.Dataset.OwnerId,
            cancellationToken
        );

        var job = await GetOwnedRunningJobAsync(workItem, cancellationToken);
        if (job is null)
        {
            var completed = await IsCompletedAsync(
                workItem,
                artifact,
                cancellationToken
            );

            return completed
                ? ImportJobCompletionOutcome.AlreadyCompleted
                : ImportJobCompletionOutcome.OwnershipLost;
        }

        var version = await _dbContext.DatasetVersions
            .AsNoTracking()
            .SingleAsync(version => version.Id == job.DatasetVersionId, cancellationToken);

        version.MarkReady(
            artifact.StorageKey,
            artifact.RowCount,
            artifact.ColumnCount,
            artifact.QualityIssueCount,
            artifact.ParquetFileSizeBytes
        );
        var retained = await _dbContext.ValidatedImportArtifacts
            .SingleOrDefaultAsync(item => item.JobId == job.Id, cancellationToken);
        if (job.RequiresValidatedArtifact != (retained is not null))
        {
            throw new InvalidDataException("The job does not have its expected validated artifact.");
        }

        if (retained is not null)
        {
            try
            {
                retained.Publish(job, workItem.Dataset.OwnerId, version, artifact.ParquetSha256);
            }
            catch (InvalidOperationException exception)
            {
                throw new InvalidDataException("The assigned artifact failed the publication checks.", exception);
            }
        }
        job.MarkCompleted();

        var versionChanges = await _dbContext.DatasetVersions
            .Where(item => item.Id == version.Id && item.Status == DatasetVersionStatus.Pending)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(item => item.StorageKey, version.StorageKey)
                    .SetProperty(item => item.RowCount, version.RowCount)
                    .SetProperty(item => item.ColumnCount, version.ColumnCount)
                    .SetProperty(item => item.QualityIssueCount, version.QualityIssueCount)
                    .SetProperty(item => item.ParquetFileSizeBytes, version.ParquetFileSizeBytes)
                    .SetProperty(item => item.Status, version.Status),
                cancellationToken
            );

        var datasetChanges = await _dbContext.Datasets
            .Where(dataset => dataset.Id == version.DatasetId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(dataset => dataset.CurrentVersionId, version.Id)
                    .SetProperty(dataset => dataset.LastUpdatedAtUtc, job.CompletedAtUtc),
                cancellationToken
            );

        var jobChanges = await _dbContext.ImportJobs
            .Where(item =>
                item.Id == job.Id
                && item.AttemptNumber == workItem.AttemptNumber
                && item.Status == ImportJobStatus.Running)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(item => item.Status, job.Status)
                    .SetProperty(item => item.LeaseExpiresAtUtc, (DateTime?)null)
                    .SetProperty(item => item.CompletedAtUtc, job.CompletedAtUtc),
                cancellationToken
            );

        if (versionChanges != 1 || datasetChanges != 1 || jobChanges != 1)
        {
            throw new InvalidOperationException("Import completion did not update all required records.");
        }

        var affectedDashboards = await _dbContext.Dashboards
            .Where(dashboard => dashboard.OwnerId == workItem.Dataset.OwnerId
                && _dbContext.Widgets.Any(widget =>
                    widget.DashboardId == dashboard.Id && widget.DatasetId == version.DatasetId))
            .OrderBy(dashboard => dashboard.Id)
            .ToListAsync(cancellationToken);

        foreach (var dashboard in affectedDashboards)
        {
            StorageCleanupQueue.InvalidateDashboardThumbnail(_dbContext, dashboard);
        }

        if (affectedDashboards.Count > 0 || retained is not null)
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return ImportJobCompletionOutcome.Completed;
    }

    public async Task<bool> IsCompletedAsync(
        ImportJobWorkItem workItem,
        ImportArtifact artifact,
        CancellationToken cancellationToken)
    {
        // A fresh verifier must wait for an outstanding COMMIT before deciding there was a rollback.
        await using var fence = _dbContext.Database.CurrentTransaction is null
            ? await _transactionFactory.BeginAsync(workItem.Dataset.OwnerId, cancellationToken)
            : null;
        return await (
            from job in _dbContext.ImportJobs.AsNoTracking()
            join version in _dbContext.DatasetVersions.AsNoTracking()
                on job.DatasetVersionId equals version.Id
            join dataset in _dbContext.Datasets.AsNoTracking()
                on version.DatasetId equals dataset.Id
            where job.Id == workItem.Job.Id
                && version.Id == workItem.Version.Id
                && dataset.Id == workItem.Dataset.Id
                && dataset.OwnerId == workItem.Dataset.OwnerId
                && job.AttemptNumber == workItem.AttemptNumber
                && job.RequiresValidatedArtifact == workItem.Job.RequiresValidatedArtifact
                && job.Status == ImportJobStatus.Completed
                && version.Status == DatasetVersionStatus.Ready
                && version.StorageKey == artifact.StorageKey
                && version.RowCount == artifact.RowCount
                && version.ColumnCount == artifact.ColumnCount
                && version.QualityIssueCount == artifact.QualityIssueCount
                && version.ParquetFileSizeBytes == artifact.ParquetFileSizeBytes
                && (!job.RequiresValidatedArtifact || _dbContext.ValidatedImportArtifacts.Any(item =>
                    item.JobId == job.Id && item.State == ValidatedImportArtifactState.Published
                    && item.StorageKey == artifact.StorageKey && item.ParquetSha256 == artifact.ParquetSha256))
            select job.Id
        ).AnyAsync(cancellationToken);
    }

    public async Task<bool> TryFailAsync(
        ImportJobWorkItem workItem,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            workItem.Dataset.OwnerId,
            cancellationToken
        );

        var job = await GetOwnedRunningJobAsync(workItem, cancellationToken);
        if (job is null)
        {
            return false;
        }

        var version = await _dbContext.DatasetVersions
            .AsNoTracking()
            .SingleAsync(version => version.Id == job.DatasetVersionId, cancellationToken);

        version.MarkFailed();
        job.MarkFailed(errorMessage);
        await RetireFailedArtifactAsync(job, cancellationToken);

        var versionChanges = await _dbContext.DatasetVersions
            .Where(item => item.Id == version.Id && item.Status == DatasetVersionStatus.Pending)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.Status, version.Status),
                cancellationToken
            );

        var jobChanges = await _dbContext.ImportJobs
            .Where(item =>
                item.Id == job.Id
                && item.AttemptNumber == workItem.AttemptNumber
                && item.Status == ImportJobStatus.Running)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(item => item.Status, job.Status)
                    .SetProperty(item => item.LeaseExpiresAtUtc, (DateTime?)null)
                    .SetProperty(item => item.ErrorMessage, job.ErrorMessage)
                    .SetProperty(item => item.CompletedAtUtc, job.CompletedAtUtc),
                cancellationToken
            );

        if (versionChanges != 1 || jobChanges != 1)
        {
            throw new InvalidOperationException("Import failure did not update all required records.");
        }

        await transaction.CommitAsync(cancellationToken);

        return true;
    }

    public async Task<ImportJob?> GetLatestByDatasetIdAsync(
        Guid datasetId,
        CancellationToken cancellationToken)
    {
        var datasetVersionIds = _dbContext.DatasetVersions
            .Where(version => version.DatasetId == datasetId)
            .Select(version => version.Id);

        return await _dbContext.ImportJobs
            .AsNoTracking()
            .Where(job => datasetVersionIds.Contains(job.DatasetVersionId))
            .OrderByDescending(job => job.CreatedAtUtc)
            .ThenByDescending(job => job.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> TryRenewLeaseAsync(
        ImportJobWorkItem workItem,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            workItem.Dataset.OwnerId,
            cancellationToken
        );

        var changed = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE import_jobs
            SET "LeaseExpiresAtUtc" = clock_timestamp() + {_options.LeaseDuration}
            WHERE "Id" = {workItem.Job.Id}
              AND "AttemptNumber" = {workItem.AttemptNumber}
              AND "Status" = {ImportJobStatus.Running.ToString()}
              AND "LeaseExpiresAtUtc" > clock_timestamp()
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return changed == 1;
    }

    public async Task<bool> TryAbandonAsync(
        ImportJobWorkItem workItem,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            workItem.Dataset.OwnerId,
            cancellationToken
        );

        var changed = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE import_jobs
            SET "LeaseExpiresAtUtc" = LEAST("LeaseExpiresAtUtc", clock_timestamp() + {_options.HeartbeatInterval})
            WHERE "Id" = {workItem.Job.Id}
              AND "AttemptNumber" = {workItem.AttemptNumber}
              AND "Status" = {ImportJobStatus.Running.ToString()}
              AND "LeaseExpiresAtUtc" > clock_timestamp()
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return changed == 1;
    }

    public async Task<bool> RecoverNextExpiredAsync(
        CancellationToken cancellationToken)
    {
        var skippedOwners = new List<Guid>();

        while (true)
        {
            var owners = await _dbContext.Database.SqlQuery<Guid>($"""
                SELECT dataset."OwnerId" AS "Value"
                FROM import_jobs AS job
                JOIN dataset_versions AS version ON version."Id" = job."DatasetVersionId"
                JOIN datasets AS dataset ON dataset."Id" = version."DatasetId"
                WHERE NOT (dataset."OwnerId" = ANY({skippedOwners.ToArray()}))
                  AND ((job."Status" = {ImportJobStatus.Running.ToString()}
                        AND (job."LeaseExpiresAtUtc" IS NULL OR job."LeaseExpiresAtUtc" <= clock_timestamp()))
                       OR (job."Status" = {ImportJobStatus.Pending.ToString()}
                           AND job."AttemptNumber" >= {_options.MaxAttempts}))
                ORDER BY job."LeaseExpiresAtUtc" NULLS FIRST, job."Id"
                LIMIT 1
                """).ToListAsync(cancellationToken);

            if (owners.Count == 0)
            {
                return false;
            }

            var ownerId = owners[0];
            skippedOwners.Add(ownerId);

            if (await TryRecoverExpiredForOwnerAsync(ownerId, cancellationToken))
            {
                return true;
            }
        }
    }

    private async Task<bool> TryRecoverExpiredForOwnerAsync(
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken
        );

        if (!await OwnerAdvisoryLock.TryAcquireAsync(_dbContext, ownerId, cancellationToken))
        {
            return false;
        }

        var recovered = await _dbContext.ImportJobs
            .FromSqlInterpolated($"""
                WITH candidate_job AS MATERIALIZED (
                    SELECT expired_job."Id"
                    FROM import_jobs AS expired_job
                    JOIN dataset_versions AS version ON version."Id" = expired_job."DatasetVersionId"
                    JOIN datasets AS dataset ON dataset."Id" = version."DatasetId"
                    WHERE dataset."OwnerId" = {ownerId}
                      AND ((expired_job."Status" = {ImportJobStatus.Running.ToString()}
                            AND (expired_job."LeaseExpiresAtUtc" IS NULL OR expired_job."LeaseExpiresAtUtc" <= clock_timestamp()))
                           OR (expired_job."Status" = {ImportJobStatus.Pending.ToString()}
                               AND expired_job."AttemptNumber" >= {_options.MaxAttempts}))
                    ORDER BY expired_job."LeaseExpiresAtUtc" NULLS FIRST, expired_job."Id"
                    LIMIT 1
                    FOR UPDATE OF expired_job SKIP LOCKED
                )
                UPDATE import_jobs AS job
                SET "Status" = CASE WHEN job."AttemptNumber" >= {_options.MaxAttempts}
                                    THEN {ImportJobStatus.Failed.ToString()} ELSE {ImportJobStatus.Pending.ToString()} END,
                    "LeaseExpiresAtUtc" = NULL,
                    "StartedAtUtc" = CASE WHEN job."AttemptNumber" >= {_options.MaxAttempts}
                                         THEN job."StartedAtUtc" ELSE NULL END,
                    "CompletedAtUtc" = CASE WHEN job."AttemptNumber" >= {_options.MaxAttempts}
                                           THEN clock_timestamp() ELSE NULL END,
                    "ErrorMessage" = CASE WHEN job."AttemptNumber" >= {_options.MaxAttempts}
                                          THEN 'Import attempt limit reached after worker lease expired.' ELSE NULL END
                FROM candidate_job AS candidate
                WHERE job."Id" = candidate."Id"
                  AND ((job."Status" = {ImportJobStatus.Running.ToString()}
                        AND (job."LeaseExpiresAtUtc" IS NULL OR job."LeaseExpiresAtUtc" <= clock_timestamp()))
                       OR (job."Status" = {ImportJobStatus.Pending.ToString()}
                           AND job."AttemptNumber" >= {_options.MaxAttempts}))
                RETURNING job.*
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var job = recovered.SingleOrDefault();
        if (job is null)
        {
            return false;
        }

        if (job.Status == ImportJobStatus.Failed)
        {
            await RetireFailedArtifactAsync(job, cancellationToken);
            var changed = await _dbContext.DatasetVersions
                .Where(version => version.Id == job.DatasetVersionId && version.Status == DatasetVersionStatus.Pending)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(version => version.Status, DatasetVersionStatus.Failed),
                    cancellationToken
                );

            if (changed != 1)
            {
                throw new InvalidOperationException("Expired import did not have a pending dataset version.");
            }
        }

        await transaction.CommitAsync(cancellationToken);

        _logger.LogWarning(
            "Recovery processed import job {ImportJobId} attempt {AttemptNumber}. Next status {Status}. Reason {RecoveryReason}.",
            job.Id,
            job.AttemptNumber,
            job.Status,
            job.Status == ImportJobStatus.Failed ? "attempt_limit_reached" : "lease_expired"
        );

        return true;
    }

    private async Task RetireFailedArtifactAsync(ImportJob job, CancellationToken cancellationToken)
    {
        if (!job.RequiresValidatedArtifact)
        {
            return;
        }

        var artifact = await _dbContext.ValidatedImportArtifacts
            .SingleOrDefaultAsync(item => item.JobId == job.Id, cancellationToken);
        if (artifact?.State == ValidatedImportArtifactState.Assigned)
        {
            artifact.RetireFailedJob(job);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<ImportJob?> GetOwnedRunningJobAsync(
        ImportJobWorkItem workItem,
        CancellationToken cancellationToken)
    {
        var jobs = await _dbContext.ImportJobs
            .FromSqlInterpolated($"""
                SELECT job.*
                FROM import_jobs AS job
                WHERE job."Id" = {workItem.Job.Id}
                  AND job."DatasetVersionId" = {workItem.Version.Id}
                  AND EXISTS (
                      SELECT 1 FROM dataset_versions AS version
                      JOIN datasets AS dataset ON dataset."Id" = version."DatasetId"
                      WHERE version."Id" = job."DatasetVersionId"
                        AND dataset."Id" = {workItem.Dataset.Id}
                        AND dataset."OwnerId" = {workItem.Dataset.OwnerId}
                  )
                  AND job."AttemptNumber" = {workItem.AttemptNumber}
                  AND job."Status" = {ImportJobStatus.Running.ToString()}
                  AND job."LeaseExpiresAtUtc" > clock_timestamp()
                FOR UPDATE OF job
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        return jobs.SingleOrDefault();
    }
}
