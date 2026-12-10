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
        var page = await _dashboardRepository.GetPageByOwnerAsync(query, cancellationToken);

        return new GetDashboardsResult.Success(page);
    }
}
