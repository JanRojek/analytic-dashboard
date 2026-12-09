using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.RenameDataset;

public sealed class RenameDatasetHandler
{
    private readonly IDatasetRepository _datasetRepository;
    private readonly IOwnerWriteTransactionFactory _transactionFactory;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public RenameDatasetHandler(
        IDatasetRepository datasetRepository,
        IOwnerWriteTransactionFactory transactionFactory,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _datasetRepository = datasetRepository;
        _transactionFactory = transactionFactory;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    public async Task<RenameDatasetResult> HandleAsync(
        RenameDatasetCommand command,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactionFactory.BeginAsync(
            command.OwnerId,
            cancellationToken
        );

        var dataset = await _datasetRepository.GetTrackedByIdAndOwnerAsync(
            command.DatasetId,
            command.OwnerId,
            cancellationToken
        );

        if (dataset is null)
        {
            return new RenameDatasetResult.NotFound();
        }

        bool changed;
        try
        {
            changed = dataset.Rename(command.Name, _timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (InvalidEntityNameException exception)
        {
            return new RenameDatasetResult.InvalidName(exception.Message);
        }

        if (changed)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return new RenameDatasetResult.Success();
    }
}
