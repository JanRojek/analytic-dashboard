namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record XlsxImportSessionPreviewRequest(
    long? ExpectedRevision,
    XlsxPreviewConfigurationRequest? Configuration,
    IReadOnlyList<string?>? ColumnNames = null
);
