using AnalyticDashboard.Application.Dashboards.Persistence;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Dashboards.CreateDashboard;

public sealed class CreateDashboardHandler
{
    private readonly IDashboardRepository _dashboardRepository;

    public CreateDashboardHandler(
        IDashboardRepository dashboardRepository)
    {
        _dashboardRepository = dashboardRepository;
    }

    public async Task<CreateDashboardResult> HandleAsync(
        CreateDashboardCommand command,
        CancellationToken cancellationToken)
    {
        Dashboard dashboard;

        try
        {
            dashboard = new Dashboard(
                command.OwnerId,
                command.Name
            );
        }
        catch (InvalidEntityNameException exception)
            when (exception.EntityType == nameof(Dashboard))
        {
            return new CreateDashboardResult.InvalidName(
                exception.Message
            );
        }

        await _dashboardRepository.AddAsync(dashboard, cancellationToken);

        return new CreateDashboardResult.Success(
            dashboard.Id
        );
    }
}
