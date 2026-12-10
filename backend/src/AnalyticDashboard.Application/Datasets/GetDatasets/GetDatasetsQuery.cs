using AnalyticDashboard.Application.Common.Pagination;

namespace AnalyticDashboard.Application.Datasets.GetDatasets;

public sealed record GetDatasetsQuery(
    Guid OwnerId,
    PaginationRequest Pagination,
    string? Search,
    bool ReadyOnly,
    DatasetReadiness[] Statuses,
    DatasetQualityFilter[] Quality,
    LastUpdatedRange[] Updated,
    DatasetSort Sort
);
