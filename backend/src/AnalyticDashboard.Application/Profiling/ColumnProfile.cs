namespace AnalyticDashboard.Application.Profiling;

public sealed record ColumnProfile(
    string Name,
    string Type,
    int NullCount,
    string? Min,
    string? Max,
    double? Avg,
    bool AvgIsApproximate = false,
    string? AvgExactValue = null,
    string? AvgError = null
);
