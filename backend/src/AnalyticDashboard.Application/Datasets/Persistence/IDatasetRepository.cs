using AnalyticDashboard.Application.Common.Pagination;
using AnalyticDashboard.Application.Datasets.GetDatasets;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.Persistence;

public interface IDatasetRepository
{
    Task<PagedResult<GetDatasetsItem>> GetPageByOwnerAsync(
        GetDatasetsQuery query,
        CancellationToken cancellationToken
    );

    Task<Dataset?> GetByIdAndOwnerAsync(
        Guid datasetId,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    Task<HashSet<Guid>> GetExistingDatasetIdsAsync(
        IReadOnlyCollection<Guid> datasetIds,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    Task<DatasetSummary> GetSummaryByOwnerAsync(
        Guid ownerId,
        CancellationToken cancellationToken
    );
}
