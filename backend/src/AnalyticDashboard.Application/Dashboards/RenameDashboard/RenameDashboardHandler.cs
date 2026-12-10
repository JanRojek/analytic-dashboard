using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Dashboards.Persistence;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Dashboards.RenameDashboard;

public sealed class RenameDashboardHandler
{
    private readonly IDashboardRepository _dashboardRepository;
    private readonly IOwnerWriteTransactionFactory _transactionFactory;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public RenameDashboardHandler(
        IDashboardRepository dashboardRepository,
        IOwnerWriteTransactionFactory transactionFactory,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _dashboardRepository = dashboardRepository;
        _transactionFactory = transactionFactory;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    public async Task<RenameDashboardResult> HandleAsync(
        RenameDashboardCommand command,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            command.OwnerId,
            cancellationToken
        );

        var dashboard = await _dashboardRepository.GetForUpdateByIdAndOwnerAsync(
            command.DashboardId,
            command.OwnerId,
            cancellationToken
        );

        if (dashboard is null)
        {
            return new RenameDashboardResult.NotFound();
        }

        bool changed;
        try
        {
            changed = dashboard.Rename(command.Name, _timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (InvalidEntityNameException exception)
        {
            return new RenameDashboardResult.InvalidName(exception.Message);
        }

        if (changed)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return new RenameDashboardResult.Success();
    }
}
