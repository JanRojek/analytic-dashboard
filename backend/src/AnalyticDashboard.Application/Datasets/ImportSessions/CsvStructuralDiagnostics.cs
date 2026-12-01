namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public enum CsvStructuralIssueKind
{
    MissingFields,
    ExtraFields,
    BlankRecord,
    InvalidEscape,
    UnexpectedCharacterAfterQuote,
    UnexpectedQuote,
    UnclosedQuote,
    NoRecords
}

public sealed record CsvStructuralIssue(
    CsvStructuralIssueKind Kind,
    long? RecordNumber,
    bool IsHeader,
    long? ActualFieldCount
);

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

public sealed class CsvStructuralValidationException : Exception
{
    public CsvStructuralDiagnostics Diagnostics { get; }

    public CsvStructuralValidationException(
        CsvStructuralDiagnostics diagnostics)
        : base("CSV structural issues must be resolved before import.")
    {
        Diagnostics = diagnostics;
    }
}
