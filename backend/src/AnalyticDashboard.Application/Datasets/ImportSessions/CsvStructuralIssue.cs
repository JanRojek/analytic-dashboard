namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record CsvStructuralIssue(
    CsvStructuralIssueKind Kind,
    long? RecordNumber,
    bool IsHeader,
    long? ActualFieldCount,
    string? RawRecord = null,
    bool RawRecordTruncated = false,
    long? RawRecordStartOffset = null,
    long? ErrorOffset = null,
    long? OriginalRawRecordStartOffset = null,
    long? OriginalErrorOffset = null,
    bool IsPreparedRecord = false
)
{
    public const string BlankHeaderMessage =
        "The first record is blank. Skip the leading lines to start at the header, or disable the header and repair the blank record.";
}
