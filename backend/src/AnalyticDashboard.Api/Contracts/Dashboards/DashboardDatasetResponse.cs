namespace AnalyticDashboard.Api.Contracts.Dashboards;

public sealed record DashboardDatasetResponse(
    Guid Id,
    string Name,
    string DatasetType,
    string? SourceFormat
);
