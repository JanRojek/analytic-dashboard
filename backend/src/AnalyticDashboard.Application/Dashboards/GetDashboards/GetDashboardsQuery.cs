using AnalyticDashboard.Application.Common.Pagination;

namespace AnalyticDashboard.Application.Dashboards.GetDashboards;

public sealed record GetDashboardsQuery(
    Guid OwnerId,
    PaginationRequest Pagination,
    string? Search,
    DashboardContentFilter[] Content,
    Guid[] DatasetIds,
    LastUpdatedRange[] Updated,
    DashboardSort Sort
);
