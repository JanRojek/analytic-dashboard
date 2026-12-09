namespace AnalyticDashboard.Application.Datasets.ImportCsvDataset;

public sealed record ImportCsvDatasetCommand(
    Guid OwnerId,
    Stream FileStream,
    string FileName,
    long FileSizeBytes
);
