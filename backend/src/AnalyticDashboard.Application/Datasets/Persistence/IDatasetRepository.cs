using AnalyticDashboard.Application.Common.Pagination;
using AnalyticDashboard.Application.Datasets.GetDatasets;
using AnalyticDashboard.Application.Datasets.GetDatasetUsage;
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

    Task<Dataset?> GetTrackedByIdAndOwnerAsync(
        Guid datasetId,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    Task<IReadOnlyList<GetDatasetUsageResult.Dashboard>?> GetUsedByDashboardsAsync(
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
