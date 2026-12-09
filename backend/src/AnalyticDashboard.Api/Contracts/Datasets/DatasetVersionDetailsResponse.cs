namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record DatasetVersionDetailsResponse(
    Guid Id,
    int VersionNumber,
    string OriginalFileName,
    int RowCount,
    int ColumnCount,
    long? SourceFileSizeBytes,
    long? ParquetFileSizeBytes
);
