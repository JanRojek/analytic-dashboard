using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Dashboards.Persistence;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Application.Widgets.Persistence;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Dashboards.DuplicateDashboard;

public sealed class DuplicateDashboardHandler
{
    private readonly IDashboardRepository _dashboardRepository;
    private readonly IWidgetRepository _widgetRepository;
    private readonly IDatasetRepository _datasetRepository;
    private readonly IOwnerWriteTransactionFactory _transactionFactory;
    private readonly IUnitOfWork _unitOfWork;

    public DuplicateDashboardHandler(
        IDashboardRepository dashboardRepository,
        IWidgetRepository widgetRepository,
        IDatasetRepository datasetRepository,
        IOwnerWriteTransactionFactory transactionFactory,
        IUnitOfWork unitOfWork)
    {
        _dashboardRepository = dashboardRepository;
        _widgetRepository = widgetRepository;
        _datasetRepository = datasetRepository;
        _transactionFactory = transactionFactory;
        _unitOfWork = unitOfWork;
    }

    public async Task<DuplicateDashboardResult> HandleAsync(
        DuplicateDashboardCommand command,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            command.OwnerId,
            cancellationToken
        );

        var widgets = await _widgetRepository.GetAllByDashboardAndOwnerAsync(
            command.DashboardId,
            command.OwnerId,
            cancellationToken
        );

        if (widgets is null)
        {
            return new DuplicateDashboardResult.NotFound();
        }

        var sourceIds = widgets.Select(widget => widget.DatasetId)
            .OfType<Guid>()
            .Distinct()
            .ToArray();

        if (sourceIds.Length > 0)
        {
            var ownedIds = await _datasetRepository.GetExistingDatasetIdsAsync(
                sourceIds,
                command.OwnerId,
                cancellationToken
            );

            if (ownedIds.Count != sourceIds.Length)
            {
                return new DuplicateDashboardResult.NotFound();
            }
        }

        Dashboard copy;
        try
        {
            copy = new Dashboard(command.OwnerId, command.Name);
        }
        catch (InvalidEntityNameException exception)
        {
            return new DuplicateDashboardResult.InvalidName(exception.Message);
        }

        _dashboardRepository.StageAdd(copy);

        foreach (var widget in widgets)
        {
            _widgetRepository.StageAdd(widget.Duplicate(copy.Id, copy.CreatedAtUtc));
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new DuplicateDashboardResult.Success(copy.Id);
    }
}
