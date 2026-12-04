using AnalyticDashboard.Application.Common.Pagination;
using AnalyticDashboard.Application.Dashboards.Persistence;

namespace AnalyticDashboard.Application.Dashboards.GetDashboards;

public sealed class GetDashboardsHandler
{
    private readonly IDashboardRepository _dashboardRepository;

    public GetDashboardsHandler(
        IDashboardRepository dashboardRepository)
    {
        _dashboardRepository = dashboardRepository;
    }

    public async Task<GetDashboardsResult> HandleAsync(
        GetDashboardsQuery query,
        CancellationToken cancellationToken)
    {
        var totalCount = await _dashboardRepository.CountByOwnerAsync(
            query.OwnerId,
            cancellationToken
        );

        var pagination = Pagination.Calculate(
            query.Pagination,
            totalCount
        );

        var dashboards = await _dashboardRepository.GetPageByOwnerAsync(
            query.OwnerId,
            pagination.Skip,
            pagination.PageSize,
            cancellationToken
        );

        var items = dashboards
            .Select(dashboard => new GetDashboardsItem(
                dashboard.Id,
                dashboard.Name,
                dashboard.CreatedAtUtc
            ))
            .ToList();

        return new GetDashboardsResult.Success(
            new PagedResult<GetDashboardsItem>(
                items,
                pagination.Page,
                pagination.PageSize,
                totalCount,
                pagination.TotalPages
            )
        );
    }
}
