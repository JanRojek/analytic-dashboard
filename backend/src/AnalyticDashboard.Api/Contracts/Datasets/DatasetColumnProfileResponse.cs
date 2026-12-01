namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record DatasetColumnProfileResponse(
    string Name,
    string Type,
    int NullCount,
    string? Min,
    string? Max,
    double? Avg
);
