using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Services.Import;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.Infrastructure.Repositories;

public sealed class ImportSessionLifecycleStore : IImportSessionLifecycleStore
{
    private readonly AppDbContext _dbContext;
    private readonly IProjectWriteTransactionFactory _transactionFactory;
    private readonly IStorageCleanupQueue _cleanupQueue;
    private readonly TimeProvider _timeProvider;
    private readonly ImportSessionOptions _options;

    public ImportSessionLifecycleStore(
        AppDbContext dbContext,
        IProjectWriteTransactionFactory transactionFactory,
        IStorageCleanupQueue cleanupQueue,
        TimeProvider timeProvider,
        IOptions<ImportSessionOptions> options)
    {
        _dbContext = dbContext;
        _transactionFactory = transactionFactory;
        _cleanupQueue = cleanupQueue;
        _timeProvider = timeProvider;
        _options = options.Value;
    }

    public async Task<CreateImportSessionResult> CreateAsync(
        Guid projectId,
        Guid ownerId,
        string originalFileName,
        long fileSizeBytes,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            projectId,
            ownerId,
            cancellationToken
        );

        if (transaction is null)
        {
            return new CreateImportSessionResult.ProjectNotFound();
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var activeCount = await _dbContext.ImportSessions.CountAsync(
            session => session.OwnerId == ownerId
                && session.Status != ImportSessionStatus.Confirmed
                && session.ExpiresAtUtc > now,
            cancellationToken
        );

        if (activeCount >= _options.MaxActiveSessionsPerOwner)
        {
            return new CreateImportSessionResult.LimitReached();
        }

        var newSession = new ImportSession(
            projectId,
            ownerId,
            originalFileName,
            fileSizeBytes,
            now,
            _options.Lifetime
        );

        _dbContext.ImportSessions.Add(newSession);

        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new CreateImportSessionResult.Created(newSession);
    }

    public async Task<ImportSession?> MarkReadyAsync(
        Guid sessionId,
        Guid projectId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            projectId,
            ownerId,
            cancellationToken
        );

        if (transaction is null)
        {
            return null;
        }

        var session = await GetFreshSessionAsync(
            sessionId,
            projectId,
            ownerId,
            cancellationToken
        );
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        if (session is null
            || session.Status != ImportSessionStatus.Uploading
            || session.IsExpired(now))
        {
            return null;
        }

        _dbContext.ImportSessions.Attach(session);
        session.MarkReady(now);

        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return session;
    }

    public async Task<CancelImportSessionResult> CancelAsync(
        Guid sessionId,
        Guid projectId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            projectId,
            ownerId,
            cancellationToken
        );

        if (transaction is null)
        {
            return new CancelImportSessionResult.NotFound();
        }

        var session = await GetFreshSessionAsync(
            sessionId,
            projectId,
            ownerId,
            cancellationToken
        );

        if (session is null)
        {
            return new CancelImportSessionResult.NotFound();
        }

        if (session.Status == ImportSessionStatus.Confirmed)
        {
            return new CancelImportSessionResult.AlreadyConfirmed();
        }

        await RemoveSessionAsync(session, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new CancelImportSessionResult.Cancelled();
    }

    public async Task<bool> ExpireNextAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var candidate = await _dbContext.ImportSessions
            .Where(session => session.ExpiresAtUtc <= now)
            .OrderBy(session => session.ExpiresAtUtc)
            .ThenBy(session => session.Id)
            .Select(session => new { session.Id, session.ProjectId, session.OwnerId })
            .FirstOrDefaultAsync(cancellationToken);

        if (candidate is null)
        {
            return false;
        }

        await using var transaction = await _transactionFactory.BeginAsync(
            candidate.ProjectId,
            candidate.OwnerId,
            cancellationToken
        );

        if (transaction is null)
        {
            return true;
        }

        var session = await GetFreshSessionAsync(
            candidate.Id,
            candidate.ProjectId,
            candidate.OwnerId,
            cancellationToken
        );

        if (session is null || !session.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
        {
            return true;
        }

        await RemoveSessionAsync(session, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return true;
    }

    private Task<ImportSession?> GetFreshSessionAsync(
        Guid sessionId,
        Guid projectId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        var tracked = _dbContext.ImportSessions.Local.SingleOrDefault(
            session => session.Id == sessionId
        );

        if (tracked is not null)
        {
            _dbContext.Entry(tracked).State = EntityState.Detached;
        }

        return _dbContext.ImportSessions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                session => session.Id == sessionId
                    && session.ProjectId == projectId
                    && session.OwnerId == ownerId,
                cancellationToken
            );
    }

    private async Task RemoveSessionAsync(
        ImportSession session,
        CancellationToken cancellationToken)
    {
        if (session.Status != ImportSessionStatus.Confirmed)
        {
            _cleanupQueue.EnqueueDatasetDeletion(session.DatasetId);
        }

        _dbContext.ImportSessions.Remove(session);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
