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
    private const long OwnerSessionLockSeed = 0x4150455253455353;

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
            cancellationToken
        );

        if (transaction is null
            || !await OwnsProjectAsync(projectId, ownerId, cancellationToken))
        {
            return new CreateImportSessionResult.ProjectNotFound();
        }

        await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT pg_advisory_xact_lock(hashtextextended({ownerId}::text, {OwnerSessionLockSeed}));
            """,
            cancellationToken
        );

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var activeCount = await (
            from session in _dbContext.ImportSessions
            join project in _dbContext.Projects on session.ProjectId equals project.Id
            where project.OwnerId == ownerId
                && session.Status != ImportSessionStatus.Confirmed
                && session.ExpiresAtUtc > now
            select session.Id
        ).CountAsync(cancellationToken);

        if (activeCount >= _options.MaxActiveSessionsPerOwner)
        {
            return new CreateImportSessionResult.LimitReached();
        }

        var newSession = new ImportSession(
            projectId,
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
            cancellationToken
        );

        if (transaction is null
            || !await OwnsProjectAsync(projectId, ownerId, cancellationToken))
        {
            return null;
        }

        var session = await GetFreshSessionAsync(
            sessionId,
            projectId,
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
            cancellationToken
        );

        if (transaction is null
            || !await OwnsProjectAsync(projectId, ownerId, cancellationToken))
        {
            return new CancelImportSessionResult.NotFound();
        }

        var session = await GetFreshSessionAsync(
            sessionId,
            projectId,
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
            .AsNoTracking()
            .Where(session => session.ExpiresAtUtc <= now)
            .OrderBy(session => session.ExpiresAtUtc)
            .ThenBy(session => session.Id)
            .Select(session => new { session.Id, session.ProjectId })
            .FirstOrDefaultAsync(cancellationToken);

        if (candidate is null)
        {
            return false;
        }

        await using var transaction = await _transactionFactory.BeginAsync(
            candidate.ProjectId,
            cancellationToken
        );

        if (transaction is null)
        {
            return true;
        }

        var session = await GetFreshSessionAsync(
            candidate.Id,
            candidate.ProjectId,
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

    private Task<bool> OwnsProjectAsync(
        Guid projectId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return _dbContext.Projects.AnyAsync(
            project => project.Id == projectId && project.OwnerId == ownerId,
            cancellationToken
        );
    }

    private Task<ImportSession?> GetFreshSessionAsync(
        Guid sessionId,
        Guid projectId,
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
                session => session.Id == sessionId && session.ProjectId == projectId,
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
