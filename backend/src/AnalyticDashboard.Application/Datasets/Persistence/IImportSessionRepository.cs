using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.Persistence;

public interface IImportSessionRepository
{
    void Add(ImportSession session);

    Task<ImportSession?> GetByIdAndProjectOwnerAsync(
        Guid sessionId,
        Guid projectId,
        Guid ownerId,
        CancellationToken cancellationToken
    );
}
