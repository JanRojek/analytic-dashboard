namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record CsvManualCorrection(
    long RecordNumber,
    bool Skip,
    string? Replacement
)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? OriginalRecordSha256 { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CsvCellOriginal>? OriginalCells { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasRecordReplacement { get; init; }
}
