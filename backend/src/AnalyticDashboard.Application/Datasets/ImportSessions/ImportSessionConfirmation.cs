namespace AnalyticDashboard.Application.Datasets.ImportSessions;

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

public abstract record ImportSessionConfirmationResult
{
    public sealed record Accepted(
        Guid DatasetId,
        Guid DatasetVersionId,
        Guid ImportJobId
    ) : ImportSessionConfirmationResult;

    public sealed record NotFound : ImportSessionConfirmationResult;

    public sealed record Conflict : ImportSessionConfirmationResult;
}
