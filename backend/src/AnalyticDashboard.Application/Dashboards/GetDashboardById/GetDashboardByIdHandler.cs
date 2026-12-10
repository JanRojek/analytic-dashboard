using AnalyticDashboard.Application.Dashboards.Persistence;

namespace AnalyticDashboard.Application.Dashboards.GetDashboardById;

public sealed class GetDashboardByIdHandler
{
    private readonly IDashboardRepository _dashboardRepository;

    public GetDashboardByIdHandler(IDashboardRepository dashboardRepository)
    {
        _dashboardRepository = dashboardRepository;
    }

    public async Task<GetDashboardByIdResult> HandleAsync(
        GetDashboardByIdQuery query,
        CancellationToken cancellationToken)
    {
        var dashboard = await _dashboardRepository.GetDetailsAsync(
            query.Id,
            query.OwnerId,
            cancellationToken
        );

        return dashboard is null ? new GetDashboardByIdResult.NotFound() : dashboard;
    }
}
