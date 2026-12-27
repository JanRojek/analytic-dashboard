namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record XlsxImportPreviewColumn(
    int Column,
    string Name,
    string SuggestedType,
    string Kind,
    int IssueCellCount,
    bool NumericPrecisionRisk,
    bool HeaderNameChanged,
    bool NameWasOverridden = false
);
