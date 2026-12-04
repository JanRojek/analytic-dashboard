using AnalyticDashboard.Application.Common.Pagination;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.GetDatasets;

public sealed class GetDatasetsHandler
{
    private readonly IDatasetRepository _datasetRepository;
    private readonly IDatasetVersionRepository _versionRepository;

    public GetDatasetsHandler(
        IDatasetRepository datasetRepository,
        IDatasetVersionRepository versionRepository)
    {
        _datasetRepository = datasetRepository;
        _versionRepository = versionRepository;
    }

    public async Task<GetDatasetsResult> HandleAsync(
        GetDatasetsQuery query,
        CancellationToken cancellationToken)
    {
        var totalCount = await _datasetRepository.CountByOwnerAsync(
            query.OwnerId,
            query.Search,
            query.ReadyOnly,
            cancellationToken
        );

        var pagination = Pagination.Calculate(
            query.Pagination,
            totalCount
        );

        var datasets = await _datasetRepository.GetPageByOwnerAsync(
            query.OwnerId,
            query.Search,
            query.ReadyOnly,
            pagination.Skip,
            pagination.PageSize,
            cancellationToken
        );

        var currentVersionIds = datasets
            .Where(dataset => dataset.CurrentVersionId.HasValue)
            .Select(dataset => dataset.CurrentVersionId!.Value)
            .ToArray();

        var versions = await _versionRepository.GetByIdsAsync(
            currentVersionIds,
            cancellationToken
        );

        var versionsById = versions.ToDictionary(
            version => version.Id
        );

        var items = datasets
            .Select(dataset =>
            {
                GetDatasetsItem.CurrentVersion? currentVersion = null;

                if (dataset.CurrentVersionId is { } versionId
                    && versionsById.TryGetValue(
                        versionId,
                        out var version)
                    && version.DatasetId == dataset.Id
                    && version is
                    {
                        Status: DatasetVersionStatus.Ready,
                        RowCount: { } rowCount,
                        ColumnCount: { } columnCount
                    })
                {
                    currentVersion = new GetDatasetsItem.CurrentVersion(
                        version.Id,
                        version.VersionNumber,
                        version.OriginalFileName,
                        rowCount,
                        columnCount
                    );
                }

                return new GetDatasetsItem(
                    dataset.Id,
                    dataset.Name,
                    dataset.CreatedAtUtc,
                    currentVersion
                );
            })
            .ToList();

        return new GetDatasetsResult.Success(
            new PagedResult<GetDatasetsItem>(
                items,
                pagination.Page,
                pagination.PageSize,
                totalCount,
                pagination.TotalPages
            )
        );
    }
}
