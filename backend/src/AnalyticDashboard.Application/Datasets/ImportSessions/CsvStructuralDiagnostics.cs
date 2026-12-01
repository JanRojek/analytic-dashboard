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
    IReadOnlyList<CsvStructuralIssue> Issues,
    bool HeaderHasIssues = false,
    long MissingDataRecordCount = 0,
    long MissingDataFieldCount = 0,
    long TrimmableExtraFieldRecordCount = 0,
    long TrimmableExtraFieldCount = 0,
    long BlankDataRecordCount = 0,
    long RepeatedHeaderRecordCount = 0,
    bool RepeatedHeaderDetectionLimited = false,
    IReadOnlyList<CsvStructuralIssue>? UnresolvedIssues = null,
    long? UnresolvedIssueCount = null
)
{
    public long AffectedCompletedRecordCount =>
        MissingFieldRecordCount + ExtraFieldRecordCount + BlankRecordCount;

    public bool HasIssues => Issues.Count > 0;
}
