namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record CsvFragmentCorrection(
    long Offset,
    string OriginalText,
    string Replacement
);
