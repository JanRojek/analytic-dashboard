namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record XlsxValidationSummary(
    XlsxValidationDiagnostics Diagnostics,
    string? SourceSha256
);
