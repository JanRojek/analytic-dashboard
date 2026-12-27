using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;

namespace AnalyticDashboard.Infrastructure.Repositories;

public sealed class ImportSessionConfirmationStore : IImportSessionConfirmationStore
{
    private readonly AppDbContext _dbContext;
    private readonly IOwnerWriteTransactionFactory _transactionFactory;
    private readonly TimeProvider _timeProvider;

    public ImportSessionConfirmationStore(
        AppDbContext dbContext,
        IOwnerWriteTransactionFactory transactionFactory,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext;
        _transactionFactory = transactionFactory;
        _timeProvider = timeProvider;
    }

    public async Task<ImportSessionConfirmationResult> ConfirmAsync(
        Guid sessionId,
        Guid ownerId,
        long expectedRevision,
        string datasetName,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            ownerId,
            cancellationToken
        );

        var tracked = _dbContext.ImportSessions.Local.SingleOrDefault(item => item.Id == sessionId);
        if (tracked is not null)
        {
            _dbContext.Entry(tracked).State = EntityState.Detached;
        }

        var sessions = await _dbContext.ImportSessions.FromSqlInterpolated($"""
            SELECT s.*
            FROM import_sessions AS s
            WHERE s."Id" = {sessionId}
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
            if (expectedRevision != session.Revision - 1)
            {
                return new ImportSessionConfirmationResult.Conflict();
            }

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
            || session.Plan is not { ValidatedRowCount: not null } plan
            || !CanConfirm(session.SourceFormat, plan))
        {
            return new ImportSessionConfirmationResult.Conflict();
        }

        var dataset = new Dataset(
            session.DatasetId,
            session.OwnerId,
            datasetName
        );
        var version = new DatasetVersion(
            session.DatasetVersionId,
            dataset.Id,
            1,
            session.SourceFormat,
            session.OriginalFileName,
            session.FileSizeBytes
        );

        var job = ImportJob.CreateValidated(
            session.SourceFormat,
            version.Id,
            session.OriginalFileName,
            session.SourceStorageKey,
            plan
        );

        var artifact = await _dbContext.ValidatedImportArtifacts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.SessionId == session.Id
                && item.State == ValidatedImportArtifactState.Ready, cancellationToken);
        if (session.RequiresValidatedArtifact != (artifact is not null))
        {
            return new ImportSessionConfirmationResult.Conflict();
        }

        if (artifact is null)
        {
            session.MarkConfirmed(job.Id, now);
        }
        else
        {
            _dbContext.ValidatedImportArtifacts.Attach(artifact);
            try
            {
                artifact.Assign(session, job, now);
            }
            catch (InvalidOperationException)
            {
                return new ImportSessionConfirmationResult.Conflict();
            }
        }

        _dbContext.Datasets.Add(dataset);
        _dbContext.DatasetVersions.Add(version);
        _dbContext.ImportJobs.Add(job);

        await _dbContext.SaveChangesAsync(cancellationToken);
        await ValidatedImportArtifactStore.RetireSessionArtifactsAsync(
            _dbContext, session, expectedRevision, cancellationToken, artifact?.Id);
        await transaction.CommitAsync(cancellationToken);

        return new ImportSessionConfirmationResult.Accepted(dataset.Id, version.Id, job.Id);
    }

    private static bool CanConfirm(ImportSourceFormat sourceFormat, IImportPlan plan)
    {
        if (!ImportColumnSchema.HasSupportedTypes(plan.Columns))
        {
            return false;
        }

        return plan switch
        {
            DelimitedTextImportPlan => sourceFormat.IsDelimitedText(),
            XlsxImportPlan xlsx => sourceFormat == ImportSourceFormat.Xlsx
                && xlsx.ValidatedSourceSha256 is not null,
            _ => false
        };
    }
}
