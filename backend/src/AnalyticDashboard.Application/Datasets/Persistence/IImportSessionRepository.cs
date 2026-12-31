using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.Persistence;

public interface IImportSessionRepository
{
    void Add(ImportSession session);

    Task SaveRevisionAsync(ImportSession session, long expectedRevision, CancellationToken cancellationToken);

    Task<ImportSessionAccess?> GetAccessAsync(Guid sessionId, Guid ownerId, CancellationToken cancellationToken);

    Task<ImportSession?> GetByIdAndOwnerAsync(
        Guid sessionId,
        Guid ownerId,
        CancellationToken cancellationToken
    );
}
