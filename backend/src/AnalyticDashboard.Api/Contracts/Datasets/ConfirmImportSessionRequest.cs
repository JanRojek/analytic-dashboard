namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ConfirmImportSessionRequest(
    long? ExpectedRevision,
    string? DatasetName
);
