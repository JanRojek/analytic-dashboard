namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record XlsxImportSessionValidationRequest(
    long? ExpectedRevision,
    IReadOnlyList<string>? ColumnTypes = null,
    IReadOnlyList<XlsxManualCorrectionRequest?>? ManualCorrections = null,
    IReadOnlyList<string?>? DateFormats = null
);
