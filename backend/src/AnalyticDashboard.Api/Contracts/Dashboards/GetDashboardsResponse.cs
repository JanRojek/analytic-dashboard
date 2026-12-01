namespace AnalyticDashboard.Api.Contracts.Dashboards;

public sealed record GetDashboardsResponse(
    IReadOnlyList<GetDashboardsResponseItem> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages
);
