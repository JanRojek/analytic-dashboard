using AnalyticDashboard.Application.Datasets.GetDatasets;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record DatasetListItemResponse(
    Guid Id,
    string Name,
    DateTime CreatedAtUtc,
    DateTime? LastUpdatedAtUtc,
    DatasetCurrentVersionResponse? CurrentVersion,
    string? SourceFormat,
    string DatasetType,
    DatasetReadiness Status,
    ImportJobStatus? LatestImportStatus,
    int? QualityIssueCount
);
