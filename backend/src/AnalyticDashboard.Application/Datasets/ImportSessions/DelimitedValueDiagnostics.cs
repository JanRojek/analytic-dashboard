namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record DelimitedValueDiagnostics(
    long IssueCount,
    IReadOnlyList<DelimitedValueIssue> Issues,
    bool HasMoreIssues
);
