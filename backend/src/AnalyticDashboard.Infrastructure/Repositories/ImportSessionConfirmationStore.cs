using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;

namespace AnalyticDashboard.Infrastructure.Repositories;

public sealed class ImportSessionConfirmationStore : IImportSessionConfirmationStore
{
    private readonly AppDbContext _dbContext;
    private readonly IProjectWriteTransactionFactory _transactionFactory;
    private readonly TimeProvider _timeProvider;

    public ImportSessionConfirmationStore(
        AppDbContext dbContext,
        IProjectWriteTransactionFactory transactionFactory,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext;
        _transactionFactory = transactionFactory;
        _timeProvider = timeProvider;
    }

    public async Task<ImportSessionConfirmationResult> ConfirmAsync(
        Guid sessionId,
        Guid projectId,
        Guid ownerId,
        long expectedRevision,
        string datasetName,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            projectId,
            ownerId,
            cancellationToken
        );

        if (transaction is null)
        {
            return new ImportSessionConfirmationResult.NotFound();
        }

        var sessions = await _dbContext.ImportSessions.FromSqlInterpolated($"""
            SELECT s.*
            FROM import_sessions AS s
            WHERE s."Id" = {sessionId}
              AND s."ProjectId" = {projectId}
              AND s."OwnerId" = {ownerId}
            FOR UPDATE OF s
            """).ToListAsync(cancellationToken);

        var session = sessions.SingleOrDefault();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        if (session is null || session.IsExpired(now))
        {
            return new ImportSessionConfirmationResult.NotFound();
        }

        if (session.Status == ImportSessionStatus.Confirmed)
        {
            if (!await _dbContext.ImportJobs.AnyAsync(
                job => job.Id == session.ConfirmedImportJobId,
                cancellationToken))
            {
                return new ImportSessionConfirmationResult.NotFound();
            }

            return new ImportSessionConfirmationResult.Accepted(
                session.DatasetId,
                session.DatasetVersionId,
                session.ConfirmedImportJobId!.Value
            );
        }

        if (session.Status != ImportSessionStatus.Ready
            || session.Revision != expectedRevision
            || session.Plan?.ValidatedRowCount is null)
        {
            return new ImportSessionConfirmationResult.Conflict();
        }

        var dataset = new Dataset(
            session.DatasetId,
            session.ProjectId,
            session.OwnerId,
            datasetName
        );
        var version = new DatasetVersion(
            session.DatasetVersionId,
            dataset.Id,
            1,
            session.OriginalFileName
        );

        var job = ImportJob.CreateValidated(
            version.Id,
            session.OriginalFileName,
            session.SourceStorageKey,
            session.Plan
        );

        session.MarkConfirmed(job.Id, now);

        _dbContext.Datasets.Add(dataset);
        _dbContext.DatasetVersions.Add(version);
        _dbContext.ImportJobs.Add(job);

        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new ImportSessionConfirmationResult.Accepted(dataset.Id, version.Id, job.Id);
    }
}
