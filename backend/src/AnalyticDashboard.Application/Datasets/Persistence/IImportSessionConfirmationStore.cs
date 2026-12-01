using AnalyticDashboard.Application.Datasets.ImportSessions;

namespace AnalyticDashboard.Application.Datasets.Persistence;

public interface IImportSessionConfirmationStore
{
    Task<ImportSessionConfirmationResult> ConfirmAsync(
        Guid sessionId,
        Guid projectId,
        Guid ownerId,
        long expectedRevision,
        string datasetName,
        CancellationToken cancellationToken
    );
}
