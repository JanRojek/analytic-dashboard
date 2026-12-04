namespace AnalyticDashboard.Application.Common.Persistence;

public interface IOwnerWriteTransactionFactory
{
    Task<IOwnerWriteTransaction> BeginAsync(
        Guid ownerId,
        CancellationToken cancellationToken
    );
}
