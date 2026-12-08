using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.Persistence;

public interface IDatasetVersionRepository
{
    Task<DatasetVersion?> GetByIdAsync(
        Guid versionId,
        Guid datasetId,
        CancellationToken cancellationToken
    );
}
