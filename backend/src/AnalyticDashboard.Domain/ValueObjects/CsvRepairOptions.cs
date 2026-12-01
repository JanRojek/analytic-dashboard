namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record CsvRepairOptions(
    bool PadMissingTrailingFields = false,
    bool TrimExtraEmptyTrailingFields = false,
    bool SkipBlankRecords = false,
    bool SkipRepeatedHeaders = false
)
{
    public bool HasEnabledRules =>
        PadMissingTrailingFields || TrimExtraEmptyTrailingFields
        || SkipBlankRecords || SkipRepeatedHeaders;
}
