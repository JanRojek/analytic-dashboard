namespace AnalyticDashboard.Application.Datasets.ImportSessions;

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
