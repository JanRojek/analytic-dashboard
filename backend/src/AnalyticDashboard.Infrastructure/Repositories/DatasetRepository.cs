using AnalyticDashboard.Application.Common.Pagination;
using AnalyticDashboard.Application.Datasets.GetDatasets;
using AnalyticDashboard.Application.Datasets.GetDatasetUsage;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;

namespace AnalyticDashboard.Infrastructure.Repositories;

public sealed class DatasetRepository : IDatasetRepository
{
    private readonly AppDbContext _dbContext;
    private readonly TimeProvider _timeProvider;

    public DatasetRepository(AppDbContext dbContext, TimeProvider timeProvider)
    {
        _dbContext = dbContext;
        _timeProvider = timeProvider;
    }

    private IQueryable<Dataset> BuildListQuery(
        Guid ownerId,
        string? search)
    {
        var query = _dbContext.Datasets
            .AsNoTracking()
            .Where(dataset => dataset.OwnerId == ownerId);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim()
                .Replace("\\", "\\\\")
                .Replace("%", "\\%")
                .Replace("_", "\\_");

            var pattern = $"%{term}%";

            query = query.Where(dataset =>
                EF.Functions.ILike(dataset.Name, pattern, "\\")
            );
        }

        return query;
    }

    public async Task<PagedResult<GetDatasetsItem>> GetPageByOwnerAsync(
        GetDatasetsQuery query,
        CancellationToken cancellationToken)
    {
        var readyVersions = _dbContext.DatasetVersions.Where(version =>
            version.Status == DatasetVersionStatus.Ready
            && version.RowCount != null
            && version.ColumnCount != null
        );

        var datedDatasets = BuildListQuery(query.OwnerId, query.Search);
        if (query.Updated.Length > 0)
        {
            var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
            var sevenDaysAgo = nowUtc.AddDays(-7);
            var thirtyDaysAgo = nowUtc.AddDays(-30);
            var lastWeek = query.Updated.Contains(LastUpdatedRange.Last7Days);
            var lastMonth = query.Updated.Contains(LastUpdatedRange.Days8To30);
            var older = query.Updated.Contains(LastUpdatedRange.OlderThan30Days);

            datedDatasets = datedDatasets.Where(item =>
                lastWeek && item.LastUpdatedAtUtc >= sevenDaysAgo && item.LastUpdatedAtUtc <= nowUtc
                || lastMonth && item.LastUpdatedAtUtc >= thirtyDaysAgo && item.LastUpdatedAtUtc < sevenDaysAgo
                || older && item.LastUpdatedAtUtc < thirtyDaysAgo
            );
        }

        var eligibleDatasets =
            from dataset in datedDatasets
            join version in readyVersions
                on new { dataset.CurrentVersionId, DatasetId = dataset.Id }
                equals new { CurrentVersionId = (Guid?)version.Id, version.DatasetId }
                into currentVersions
            from version in currentVersions.DefaultIfEmpty()
            where !query.ReadyOnly || version != null
            select new { Dataset = dataset, Version = version };

        if (query.Quality.Length > 0)
        {
            var hasIssues = query.Quality.Contains(DatasetQualityFilter.HasIssues);
            var noIssues = query.Quality.Contains(DatasetQualityFilter.NoIssues);
            var notAssessed = query.Quality.Contains(DatasetQualityFilter.NotAssessed);

            eligibleDatasets = eligibleDatasets.Where(item =>
                item.Version != null
                && (hasIssues && item.Version.QualityIssueCount > 0
                    || noIssues && item.Version.QualityIssueCount == 0
                    || notAssessed && item.Version.QualityIssueCount == null)
            );
        }

        var datasets =
            from item in eligibleDatasets
            from latestJob in (
                from job in _dbContext.ImportJobs.AsNoTracking()
                join jobVersion in _dbContext.DatasetVersions
                    on job.DatasetVersionId equals jobVersion.Id
                where jobVersion.DatasetId == item.Dataset.Id
                orderby job.CreatedAtUtc descending, job.Id descending
                select job
            ).Take(1).DefaultIfEmpty()
            let latestImportStatus = latestJob == null
                ? null
                : (ImportJobStatus?)latestJob.Status
            let status = item.Version != null
                ? DatasetReadiness.Ready
                : latestImportStatus == ImportJobStatus.Pending ? DatasetReadiness.Pending
                : latestImportStatus == ImportJobStatus.Running ? DatasetReadiness.Importing
                : latestImportStatus == ImportJobStatus.Failed ? DatasetReadiness.Failed
                : DatasetReadiness.Unknown
            select new
            {
                item.Dataset,
                item.Version,
                Status = status,
                LatestImportStatus = latestImportStatus
            };

        var statuses = query.Statuses;
        if (statuses.Length > 0)
        {
            datasets = datasets.Where(item => statuses.Contains(item.Status));
        }

        var totalCount = statuses.Length > 0
            ? await datasets.CountAsync(cancellationToken)
            : await eligibleDatasets.CountAsync(cancellationToken);
        var pagination = Pagination.Calculate(query.Pagination, totalCount);

        var ordered = query.Sort switch
        {
            DatasetSort.LastUpdated => datasets.OrderBy(item => item.Dataset.LastUpdatedAtUtc == null)
                .ThenByDescending(item => item.Dataset.LastUpdatedAtUtc),
            DatasetSort.Newest => datasets.OrderByDescending(item => item.Dataset.CreatedAtUtc),
            DatasetSort.Oldest => datasets.OrderBy(item => item.Dataset.CreatedAtUtc),
            DatasetSort.NameAscending => datasets.OrderBy(item => item.Dataset.Name),
            DatasetSort.NameDescending => datasets.OrderByDescending(item => item.Dataset.Name),
            DatasetSort.MostRows => datasets.OrderBy(item => item.Version == null)
                .ThenByDescending(item => item.Version!.RowCount),
            DatasetSort.FewestRows => datasets.OrderBy(item => item.Version == null)
                .ThenBy(item => item.Version!.RowCount),
            DatasetSort.MostIssues => datasets.OrderBy(item => item.Version!.QualityIssueCount == null)
                .ThenByDescending(item => item.Version!.QualityIssueCount),
            _ => throw new ArgumentOutOfRangeException(nameof(query.Sort))
        };

        var items = await ordered.ThenBy(item => item.Dataset.Id)
            .Skip(pagination.Skip)
            .Take(pagination.PageSize)
            .Select(item => new GetDatasetsItem(
                item.Dataset.Id,
                item.Dataset.Name,
                item.Dataset.CreatedAtUtc,
                item.Dataset.LastUpdatedAtUtc,
                item.Version == null
                    ? null
                    : new GetDatasetsItem.CurrentVersion(
                        item.Version.Id,
                        item.Version.VersionNumber,
                        item.Version.OriginalFileName,
                        item.Version.RowCount!.Value,
                        item.Version.ColumnCount!.Value,
                        item.Version.QualityIssueCount
                    ),
                item.Status,
                item.LatestImportStatus
            ))
            .ToListAsync(cancellationToken);

        return new PagedResult<GetDatasetsItem>(
            items,
            pagination.Page,
            pagination.PageSize,
            totalCount,
            pagination.TotalPages
        );
    }

    public async Task<Dataset?> GetByIdAndOwnerAsync(
        Guid datasetId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Datasets
            .Where(dataset =>
                dataset.Id == datasetId
                && dataset.OwnerId == ownerId
            )
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);
    }

    public Task<Dataset?> GetTrackedByIdAndOwnerAsync(
        Guid datasetId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return _dbContext.Datasets.SingleOrDefaultAsync(
            dataset => dataset.Id == datasetId && dataset.OwnerId == ownerId,
            cancellationToken
        );
    }

    public async Task<IReadOnlyList<GetDatasetUsageResult.Dashboard>?> GetUsedByDashboardsAsync(
        Guid datasetId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Datasets
            .AsNoTracking()
            .AsSingleQuery()
            .Where(dataset => dataset.Id == datasetId && dataset.OwnerId == ownerId)
            .Select(dataset => _dbContext.Dashboards
                .Where(dashboard => dashboard.OwnerId == ownerId
                    && _dbContext.Widgets.Any(widget =>
                        widget.DatasetId == dataset.Id && widget.DashboardId == dashboard.Id
                    ))
                .OrderBy(dashboard => dashboard.Name)
                .ThenBy(dashboard => dashboard.Id)
                .Select(dashboard => new GetDatasetUsageResult.Dashboard(dashboard.Id, dashboard.Name))
                .ToList())
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<HashSet<Guid>> GetExistingDatasetIdsAsync(
        IReadOnlyCollection<Guid> datasetIds,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        var ids = await _dbContext.Datasets
            .Where(dataset =>
                datasetIds.Contains(dataset.Id)
                && dataset.OwnerId == ownerId)
            .Select(dataset => dataset.Id)
            .ToListAsync(cancellationToken);

        return ids.ToHashSet();
    }

    public async Task<DatasetSummary> GetSummaryByOwnerAsync(
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        var summary = await (
            from dataset in BuildListQuery(ownerId, search: null)
            join version in _dbContext.DatasetVersions.AsNoTracking()
                on new
                {
                    VersionId = dataset.CurrentVersionId,
                    DatasetId = dataset.Id
                }
                equals new
                {
                    VersionId = (Guid?)version.Id,
                    version.DatasetId
                }
                into versions
            from version in versions.DefaultIfEmpty()
            group version by 1 into grouped
            select new DatasetSummary(
                grouped.Count(),

                grouped.Count(version =>
                    version != null
                    && version.Status == DatasetVersionStatus.Ready
                    && version.RowCount != null
                    && version.ColumnCount != null
                ),

                grouped.Sum(version =>
                    version != null
                    && version.Status == DatasetVersionStatus.Ready
                    && version.RowCount != null
                    && version.ColumnCount != null
                        ? version.RowCount
                        : 0L
                ) ?? 0L
            )
        ).SingleOrDefaultAsync(cancellationToken);

        return summary ?? new DatasetSummary(0, 0, 0);
    }
}
