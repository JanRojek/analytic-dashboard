namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record CsvFragmentCorrectionRequest(
    long? Offset,
    string? OriginalText,
    string? Replacement
);
