namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ImportSessionPreviewRequest(
    long? ExpectedRevision,
    CsvPreviewConfigurationRequest? Configuration,
    IReadOnlyList<string?>? ColumnNames = null
);
