namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record CsvManualCorrection(
    long RecordNumber,
    bool Skip,
    string? Replacement
);
