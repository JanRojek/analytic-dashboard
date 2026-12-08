using AnalyticDashboard.Application.Datasets.Persistence;

namespace AnalyticDashboard.Application.Datasets.GetDatasets;

public sealed class GetDatasetsHandler
{
    private readonly IDatasetRepository _datasetRepository;

    public GetDatasetsHandler(IDatasetRepository datasetRepository)
    {
        _datasetRepository = datasetRepository;
    }

    public async Task<GetDatasetsResult> HandleAsync(
        GetDatasetsQuery query,
        CancellationToken cancellationToken)
    {
        var page = await _datasetRepository.GetPageByOwnerAsync(
            query,
            cancellationToken
        );

        return new GetDatasetsResult.Success(page);
    }
}
