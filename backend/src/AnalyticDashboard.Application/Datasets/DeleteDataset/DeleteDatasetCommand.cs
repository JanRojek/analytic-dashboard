namespace AnalyticDashboard.Application.Datasets.DeleteDataset;

public sealed record DeleteDatasetCommand(
    Guid DatasetId,
    Guid OwnerId
);
