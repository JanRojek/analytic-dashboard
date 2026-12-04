using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.Persistence;

public interface IImportSessionRepository
{
    void Add(ImportSession session);

    Task<ImportSession?> GetByIdAndOwnerAsync(
        Guid sessionId,
        Guid ownerId,
        CancellationToken cancellationToken
    );
}
