namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record XlsxValidationColumnDiagnostics(
    int Column,
    long IssueCount,
    long RawFormattedTextCount
);
