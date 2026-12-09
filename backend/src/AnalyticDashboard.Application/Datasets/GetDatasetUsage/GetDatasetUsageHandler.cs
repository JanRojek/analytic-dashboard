using AnalyticDashboard.Application.Datasets.Persistence;

namespace AnalyticDashboard.Application.Datasets.GetDatasetUsage;

public sealed class GetDatasetUsageHandler
{
    private readonly IDatasetRepository _datasetRepository;

    public GetDatasetUsageHandler(IDatasetRepository datasetRepository)
    {
        _datasetRepository = datasetRepository;
    }

    public async Task<GetDatasetUsageResult> HandleAsync(
        GetDatasetUsageQuery query,
        CancellationToken cancellationToken)
    {
        var dashboards = await _datasetRepository.GetUsedByDashboardsAsync(
            query.DatasetId,
            query.OwnerId,
            cancellationToken
        );

        return dashboards is null
            ? new GetDatasetUsageResult.NotFound()
            : new GetDatasetUsageResult.Found(dashboards);
    }
}
