using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.GetDatasets;

public sealed record GetDatasetsItem(
    Guid Id,
    string Name,
    DateTime CreatedAtUtc,
    DateTime? LastUpdatedAtUtc,
    GetDatasetsItem.CurrentVersion? Version,
    ImportSourceFormat? SourceFormat,
    DatasetReadiness Status,
    ImportJobStatus? LatestImportStatus
)
{
    public sealed record CurrentVersion(
        Guid Id,
        int VersionNumber,
        string OriginalFileName,
        int RowCount,
        int ColumnCount,
        int? QualityIssueCount
    );
}
