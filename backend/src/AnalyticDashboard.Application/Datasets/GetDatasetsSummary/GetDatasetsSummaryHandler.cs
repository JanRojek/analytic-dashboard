using AnalyticDashboard.Application.Datasets.Persistence;

namespace AnalyticDashboard.Application.Datasets.GetDatasetsSummary;

public sealed class GetDatasetsSummaryHandler
{
    private readonly IDatasetRepository _datasetRepository;

    public GetDatasetsSummaryHandler(
        IDatasetRepository datasetRepository)
    {
        _datasetRepository = datasetRepository;
    }

    public async Task<GetDatasetsSummaryResult> HandleAsync(
        GetDatasetsSummaryQuery query,
        CancellationToken cancellationToken)
    {
        var summary = await _datasetRepository.GetSummaryByOwnerAsync(
            query.OwnerId,
            cancellationToken
        );

        return new GetDatasetsSummaryResult.Success(
            summary.TotalCount,
            summary.ReadyCount,
            summary.TotalRows
        );
    }
}
