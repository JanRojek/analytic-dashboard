namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record DatasetResponse(
    Guid Id,
    string Name,
    DateTime CreatedAtUtc,
    DateTime? LastUpdatedAtUtc,
    DatasetVersionDetailsResponse? CurrentVersion
);
