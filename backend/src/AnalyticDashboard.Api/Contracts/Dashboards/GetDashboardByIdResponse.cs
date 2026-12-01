namespace AnalyticDashboard.Api.Contracts.Dashboards;

public sealed record GetDashboardByIdResponse(
    Guid Id,
    Guid ProjectId,
    string Name,
    long Revision,
    DateTime CreatedAtUtc
);
