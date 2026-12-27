namespace AnalyticDashboard.Application.Datasets.Persistence;

public sealed record ImportArtifact(
    string StorageKey,
    int RowCount,
    int ColumnCount,
    int? QualityIssueCount,
    long ParquetFileSizeBytes,
    string? ParquetSha256 = null
);
