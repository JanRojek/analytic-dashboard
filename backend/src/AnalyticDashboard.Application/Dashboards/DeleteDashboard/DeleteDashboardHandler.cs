using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Dashboards.Persistence;

namespace AnalyticDashboard.Application.Dashboards.DeleteDashboard;

public sealed class DeleteDashboardHandler
{
    private readonly IDashboardRepository _dashboardRepository;
    private readonly IProjectWriteTransactionFactory _transactionFactory;

    public DeleteDashboardHandler(
        IDashboardRepository dashboardRepository,
        IProjectWriteTransactionFactory transactionFactory)
    {
        _dashboardRepository = dashboardRepository;
        _transactionFactory = transactionFactory;
    }

    public async Task<DeleteDashboardResult> HandleAsync(
        DeleteDashboardCommand command,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            command.ProjectId,
            command.OwnerId,
            cancellationToken
        );

        if (transaction is null)
        {
            return new DeleteDashboardResult.NotFound();
        }

        var deleted = await _dashboardRepository.DeleteByIdAndProjectOwnerAsync(
            command.Id,
            command.ProjectId,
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
