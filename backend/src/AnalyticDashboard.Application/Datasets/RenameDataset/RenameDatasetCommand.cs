namespace AnalyticDashboard.Application.Datasets.RenameDataset;

public sealed record RenameDatasetCommand(Guid DatasetId, Guid OwnerId, string? Name);
