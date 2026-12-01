namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record CsvStructuralIssue(
    CsvStructuralIssueKind Kind,
    long? RecordNumber,
    bool IsHeader,
    long? ActualFieldCount,
    string? RawRecord = null,
    bool RawRecordTruncated = false
);
