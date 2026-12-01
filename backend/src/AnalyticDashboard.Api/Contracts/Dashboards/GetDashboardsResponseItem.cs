namespace AnalyticDashboard.Api.Contracts.Dashboards;

public sealed record GetDashboardsResponseItem(
    Guid Id,
    Guid ProjectId,
    string Name,
    DateTime CreatedAtUtc
);
