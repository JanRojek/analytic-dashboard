namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record QueryDatasetItemResponse(
    string? Label,
    double Value,
    string? ExactValue = null,
    bool IsApproximate = false
);
