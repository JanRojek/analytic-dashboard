namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ConfirmImportSessionResponse(
    Guid DatasetId,
    Guid DatasetVersionId,
    Guid ImportJobId
);
