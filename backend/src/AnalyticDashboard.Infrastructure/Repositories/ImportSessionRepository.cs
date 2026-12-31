using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;

namespace AnalyticDashboard.Infrastructure.Repositories;

public sealed class ImportSessionRepository : IImportSessionRepository
{
    private readonly AppDbContext _dbContext;
    private readonly IOwnerWriteTransactionFactory _transactionFactory;

    public ImportSessionRepository(AppDbContext dbContext, IOwnerWriteTransactionFactory transactionFactory)
    {
        _dbContext = dbContext;
        _transactionFactory = transactionFactory;
    }

    public void Add(ImportSession session)
    {
        _dbContext.ImportSessions.Add(session);
    }

    public async Task SaveRevisionAsync(
        ImportSession session,
        long expectedRevision,
        CancellationToken cancellationToken)
    {
        var entry = _dbContext.Entry(session);
        if (entry.State != EntityState.Modified || session.Status != ImportSessionStatus.Ready
            || session.RequiresValidatedArtifact || session.Revision != checked(expectedRevision + 1)
            || entry.Property(item => item.Revision).OriginalValue != expectedRevision)
        {
            throw new InvalidOperationException("Expected a single tracked session revision change.");
        }

        await using var transaction = await _transactionFactory.BeginAsync(session.OwnerId, cancellationToken);
        await ((IUnitOfWork)_dbContext).SaveChangesAsync(cancellationToken);
        await ValidatedImportArtifactStore.RetireSessionArtifactsAsync(
            _dbContext, session, expectedRevision, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public Task<ImportSessionAccess?> GetAccessAsync(Guid sessionId, Guid ownerId, CancellationToken cancellationToken) =>
        _dbContext.ImportSessions.Where(s => s.Id == sessionId && s.OwnerId == ownerId)
            .Select(s => new ImportSessionAccess(s.Revision, s.Status, s.ExpiresAtUtc))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<ImportSession?> GetByIdAndOwnerAsync(
        Guid sessionId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return _dbContext.ImportSessions
            .SingleOrDefaultAsync(session =>
                session.Id == sessionId
                && session.OwnerId == ownerId,
                cancellationToken
            );
    }
}
