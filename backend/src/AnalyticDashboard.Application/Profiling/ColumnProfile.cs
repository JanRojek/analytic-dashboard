namespace AnalyticDashboard.Application.Profiling;

public sealed record ColumnProfile(
    string Name,
    string Type,
    int NullCount,
    string? Min,
    string? Max,
    double? Avg
);
