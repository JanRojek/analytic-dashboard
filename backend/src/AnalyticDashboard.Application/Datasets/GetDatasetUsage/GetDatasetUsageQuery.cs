namespace AnalyticDashboard.Application.Datasets.GetDatasetUsage;

public sealed record GetDatasetUsageQuery(Guid DatasetId, Guid OwnerId);
