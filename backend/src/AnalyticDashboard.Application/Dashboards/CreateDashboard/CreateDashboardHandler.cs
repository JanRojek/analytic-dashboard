using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Dashboards.Persistence;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Dashboards.CreateDashboard;

public sealed class CreateDashboardHandler
{
    private readonly IDashboardRepository _dashboardRepository;

    private readonly IUnitOfWork _unitOfWork;

    public CreateDashboardHandler(
        IDashboardRepository dashboardRepository,
        IUnitOfWork unitOfWork)
    {
        _dashboardRepository = dashboardRepository;
        _unitOfWork = unitOfWork;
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

        _dashboardRepository.StageAdd(dashboard);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new CreateDashboardResult.Success(
            dashboard.Id
        );
    }
}
