namespace AnalyticDashboard.Api.Contracts.Dashboards;

public sealed record GetDashboardByIdResponse(
    Guid Id,
    string Name,
    long Revision,
    DateTime CreatedAtUtc
);
