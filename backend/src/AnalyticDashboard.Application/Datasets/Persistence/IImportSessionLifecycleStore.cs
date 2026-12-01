using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.Persistence;

public interface IImportSessionLifecycleStore
{
    Task<CreateImportSessionResult> CreateAsync(
        Guid projectId,
        Guid ownerId,
        string originalFileName,
        long fileSizeBytes,
        CancellationToken cancellationToken
    );

    Task<ImportSession?> MarkReadyAsync(
        Guid sessionId,
        Guid projectId,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    Task<CancelImportSessionResult> CancelAsync(
        Guid sessionId,
        Guid projectId,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    Task<bool> ExpireNextAsync(CancellationToken cancellationToken);
}
