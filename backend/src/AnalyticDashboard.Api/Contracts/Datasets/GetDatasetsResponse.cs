namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record GetDatasetsResponse(
    IReadOnlyList<DatasetListItemResponse> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages
);
