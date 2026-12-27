namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record XlsxValidationDiagnostics(
    int RowCount,
    long IssueCount,
    IReadOnlyList<XlsxValidationIssue> Issues,
    IReadOnlyList<XlsxValidationColumnDiagnostics> Columns,
    bool HasMoreIssues,
    int AppliedCorrectionCount = 0,
    int NullCorrectionCount = 0
);
