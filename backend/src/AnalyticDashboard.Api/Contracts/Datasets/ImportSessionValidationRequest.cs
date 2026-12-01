namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ImportSessionValidationRequest(
    long? ExpectedRevision,
    IReadOnlyList<string>? ColumnTypes
);
