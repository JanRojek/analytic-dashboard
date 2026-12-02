namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record CsvRepairSummary(
    long PaddedRecordCount,
    long PaddedFieldCount,
    long TrimmedRecordCount,
    long TrimmedFieldCount,
    long SkippedBlankRecordCount,
    long SkippedRepeatedHeaderCount,
    long ManuallyReplacedRecordCount = 0,
    long ManuallySkippedRecordCount = 0,
    long FragmentCorrectionCount = 0
)
{
    public long RepairedRecordCount => checked(PaddedRecordCount + TrimmedRecordCount + ManuallyReplacedRecordCount);

    public long SkippedRecordCount => checked(SkippedBlankRecordCount + SkippedRepeatedHeaderCount + ManuallySkippedRecordCount);

    public bool HasChanges => RepairedRecordCount != 0 || SkippedRecordCount != 0
        || FragmentCorrectionCount != 0;
}
