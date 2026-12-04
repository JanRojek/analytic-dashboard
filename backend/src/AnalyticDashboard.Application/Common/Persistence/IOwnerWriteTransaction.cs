namespace AnalyticDashboard.Application.Common.Persistence;

public interface IOwnerWriteTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}
