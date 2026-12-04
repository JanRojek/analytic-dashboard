using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Dashboards.Persistence;

namespace AnalyticDashboard.Application.Dashboards.DeleteDashboard;

public sealed class DeleteDashboardHandler
{
    private readonly IDashboardRepository _dashboardRepository;
    private readonly IOwnerWriteTransactionFactory _transactionFactory;

    public DeleteDashboardHandler(
        IDashboardRepository dashboardRepository,
        IOwnerWriteTransactionFactory transactionFactory)
    {
        _dashboardRepository = dashboardRepository;
        _transactionFactory = transactionFactory;
    }

    public async Task<DeleteDashboardResult> HandleAsync(
        DeleteDashboardCommand command,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            command.OwnerId,
            cancellationToken
        );

        var deleted = await _dashboardRepository.DeleteByIdAndOwnerAsync(
            command.Id,
            command.OwnerId,
            cancellationToken
        );

        if (!deleted)
        {
            return new DeleteDashboardResult.NotFound();
        }

        await transaction.CommitAsync(cancellationToken);

        return new DeleteDashboardResult.Success();
    }
}
