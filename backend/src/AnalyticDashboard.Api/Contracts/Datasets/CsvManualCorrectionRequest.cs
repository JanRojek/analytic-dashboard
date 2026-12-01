namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record CsvManualCorrectionRequest(
    long RecordNumber,
    bool Skip,
    string? Replacement
);
