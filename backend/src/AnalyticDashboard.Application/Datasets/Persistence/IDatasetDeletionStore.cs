namespace AnalyticDashboard.Application.Datasets.Persistence;

public interface IDatasetDeletionStore
{
    Task<DatasetDeletionOutcome> DeleteAsync(
        Guid datasetId,
        Guid ownerId,
        CancellationToken cancellationToken
    );
}
