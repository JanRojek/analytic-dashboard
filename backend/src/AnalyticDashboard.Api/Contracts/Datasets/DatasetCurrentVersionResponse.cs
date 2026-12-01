namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record DatasetCurrentVersionResponse(
    Guid Id,
    int VersionNumber,
    string OriginalFileName,
    int RowCount,
    int ColumnCount
);
