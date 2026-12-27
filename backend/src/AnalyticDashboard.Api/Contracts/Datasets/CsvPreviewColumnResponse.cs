namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record CsvPreviewColumnResponse(
    string Name,
    string SuggestedType,
    string ImportType,
    bool NumericPrecisionRisk = false
);
