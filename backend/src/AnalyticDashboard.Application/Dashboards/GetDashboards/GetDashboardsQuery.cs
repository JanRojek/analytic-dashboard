using AnalyticDashboard.Application.Common.Pagination;

namespace AnalyticDashboard.Application.Dashboards.GetDashboards;

public sealed record GetDashboardsQuery(
    Guid OwnerId,
    PaginationRequest Pagination
);
