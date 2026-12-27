namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record CsvPreviewColumn(
    string Name,
    string SuggestedType,
    string ImportType,
    bool NumericPrecisionRisk = false
);
