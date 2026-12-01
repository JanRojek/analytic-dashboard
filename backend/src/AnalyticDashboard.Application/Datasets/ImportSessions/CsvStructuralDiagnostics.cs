namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record CsvStructuralDiagnostics(
    int ExpectedFieldCount,
    bool HasHeader,
    long CompletedRecordCount,
    long MissingFieldRecordCount,
    long ExtraFieldRecordCount,
    long BlankRecordCount,
    bool IsComplete,
    bool HasUncertainRecordBoundaries,
    bool IssuesTruncated,
    IReadOnlyList<CsvStructuralIssue> Issues
)
{
    public long AffectedCompletedRecordCount =>
        MissingFieldRecordCount + ExtraFieldRecordCount + BlankRecordCount;

    public bool HasIssues => Issues.Count > 0;
}
