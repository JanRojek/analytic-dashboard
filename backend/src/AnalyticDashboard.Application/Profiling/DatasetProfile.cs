namespace AnalyticDashboard.Application.Profiling;

public sealed record DatasetProfile(
    Guid Id,
    string Name,
    string OriginalFileName,
    int RowCount,
    int ColumnCount,
    IReadOnlyList<ColumnProfile> Columns,
    IReadOnlyList<IReadOnlyDictionary<string, string?>> PreviewRows
);
