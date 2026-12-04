using System.Data;

using AnalyticDashboard.Application.Common.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AnalyticDashboard.Infrastructure.Data;

public sealed class OwnerWriteTransactionFactory : IOwnerWriteTransactionFactory
{
    private readonly AppDbContext _dbContext;

    public OwnerWriteTransactionFactory(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IOwnerWriteTransaction> BeginAsync(
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        var transaction = await _dbContext.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken
        );

        try
        {
            await OwnerAdvisoryLock.AcquireAsync(_dbContext, ownerId, cancellationToken);

            return new OwnerWriteTransaction(transaction);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private sealed class OwnerWriteTransaction : IOwnerWriteTransaction
    {
        private readonly IDbContextTransaction _transaction;

        public OwnerWriteTransaction(IDbContextTransaction transaction)
        {
            _transaction = transaction;
        }

        public Task CommitAsync(CancellationToken cancellationToken)
        {
            return _transaction.CommitAsync(cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            return _transaction.DisposeAsync();
        }
    }
}
