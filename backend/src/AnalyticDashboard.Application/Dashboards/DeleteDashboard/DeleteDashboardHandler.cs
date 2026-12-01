using AnalyticDashboard.Application.Dashboards.Persistence;

namespace AnalyticDashboard.Application.Dashboards.DeleteDashboard;

public sealed class DeleteDashboardHandler
{
    private readonly IDashboardRepository _dashboardRepository;

    public DeleteDashboardHandler(IDashboardRepository dashboardRepository)
    {
        _dashboardRepository = dashboardRepository;
    }

    public async Task<DeleteDashboardResult> HandleAsync(
        DeleteDashboardCommand command,
        CancellationToken cancellationToken)
    {
        var deleted = await _dashboardRepository.DeleteByIdAndProjectOwnerAsync(
            command.Id,
            command.ProjectId,
            command.OwnerId,
            cancellationToken
        );

        return deleted
            ? new DeleteDashboardResult.Success()
            : new DeleteDashboardResult.NotFound();
    }
}
