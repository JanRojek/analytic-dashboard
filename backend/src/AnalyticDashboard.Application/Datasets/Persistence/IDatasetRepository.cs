using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.Persistence;

public interface IDatasetRepository
{
    Task<int> CountByOwnerAsync(
        Guid ownerId,
        string? search,
        bool readyOnly,
        CancellationToken cancellationToken
    );

    Task<IReadOnlyList<Dataset>> GetPageByOwnerAsync(
        Guid ownerId,
        string? search,
        bool readyOnly,
        int skip,
        int take,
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
