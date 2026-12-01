namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record QueryDatasetResponse(
    IReadOnlyList<QueryDatasetItemResponse> Items
);
