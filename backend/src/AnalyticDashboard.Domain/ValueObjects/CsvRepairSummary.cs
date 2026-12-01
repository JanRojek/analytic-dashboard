namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record CsvRepairSummary(
    long PaddedRecordCount,
    long PaddedFieldCount,
    long TrimmedRecordCount,
    long TrimmedFieldCount,
    long SkippedBlankRecordCount,
    long SkippedRepeatedHeaderCount
)
{
    public long RepairedRecordCount => checked(PaddedRecordCount + TrimmedRecordCount);

    public long SkippedRecordCount => checked(SkippedBlankRecordCount + SkippedRepeatedHeaderCount);

    public bool HasChanges => RepairedRecordCount != 0 || SkippedRecordCount != 0;
}
