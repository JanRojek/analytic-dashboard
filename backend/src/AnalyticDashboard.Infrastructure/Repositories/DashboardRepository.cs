using System.Data;

using AnalyticDashboard.Application.Common.Pagination;
using AnalyticDashboard.Application.Dashboards.GetDashboardById;
using AnalyticDashboard.Application.Dashboards.GetDashboards;
using AnalyticDashboard.Application.Dashboards.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.EntityFrameworkCore;

namespace AnalyticDashboard.Infrastructure.Repositories;

public sealed class DashboardRepository : IDashboardRepository
{
    private readonly AppDbContext _dbContext;
    private readonly TimeProvider _timeProvider;

    public DashboardRepository(AppDbContext dbContext, TimeProvider timeProvider)
    {
        _dbContext = dbContext;
        _timeProvider = timeProvider;
    }

    public void StageAdd(Dashboard dashboard) => _dbContext.Dashboards.Add(dashboard);

    public void InvalidateThumbnail(Dashboard dashboard) =>
        StorageCleanupQueue.InvalidateDashboardThumbnail(_dbContext, dashboard);

    public async Task<DashboardEditorSnapshot?> GetEditorSnapshotAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead,
            cancellationToken
        );

        var dashboard = await _dbContext.Dashboards
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.Id == dashboardId && item.OwnerId == ownerId,
                cancellationToken
            );

        if (dashboard == null)
        {
            return null;
        }

        var widgets = await _dbContext.Widgets
            .Where(widget => widget.DashboardId == dashboard.Id)
            .AsNoTracking()
            .OrderBy(widget => widget.CreatedAtUtc)
            .ThenBy(widget => widget.Id)
            .ToListAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return new DashboardEditorSnapshot(dashboard, widgets);
    }

    public async Task<Dashboard?> GetForUpdateByIdAndOwnerAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Dashboards
            .Where(dashboard =>
                dashboard.Id == dashboardId
                && dashboard.OwnerId == ownerId)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<GetDashboardByIdResult.Found?> GetDetailsAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Dashboards
            .AsNoTracking()
            .AsSingleQuery()
            .Where(dashboard => dashboard.Id == dashboardId && dashboard.OwnerId == ownerId)
            .Select(dashboard => new GetDashboardByIdResult.Found(
                dashboard.Id,
                dashboard.Name,
                dashboard.Revision,
                dashboard.CreatedAtUtc,
                dashboard.LastUpdatedAtUtc,
                _dbContext.Widgets.Count(widget => widget.DashboardId == dashboard.Id),
                _dbContext.Datasets
                    .Where(dataset => dataset.OwnerId == ownerId && _dbContext.Widgets.Any(widget =>
                        widget.DashboardId == dashboard.Id && widget.DatasetId == dataset.Id))
                    .OrderBy(dataset => dataset.Name)
                    .ThenBy(dataset => dataset.Id)
                    .Select(dataset => new DashboardDatasetItem(
                        dataset.Id,
                        dataset.Name,
                        _dbContext.DatasetVersions
                            .Where(version =>
                                version.Id == dataset.CurrentVersionId
                                && version.DatasetId == dataset.Id
                                && version.Status == DatasetVersionStatus.Ready
                                && version.RowCount != null
                                && version.ColumnCount != null)
                            .Select(version => (ImportSourceFormat?)version.SourceFormat)
                            .FirstOrDefault()
                        ??
                        (
                            from job in _dbContext.ImportJobs
                            join version in _dbContext.DatasetVersions
                                on job.DatasetVersionId equals version.Id
                            where version.DatasetId == dataset.Id
                            orderby job.CreatedAtUtc descending, job.Id descending
                            select (ImportSourceFormat?)job.SourceFormat
                        ).FirstOrDefault()
                    ))
                    .ToList()
            ))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> DeleteByIdAndOwnerAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        var dashboard = await GetForUpdateByIdAndOwnerAsync(dashboardId, ownerId, cancellationToken);
        if (dashboard is null)
        {
            return false;
        }

        StorageCleanupQueue.StageThumbnailDeletion(_dbContext, dashboard);
        _dbContext.Dashboards.Remove(dashboard);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<long?> GetDashboardCurrentRevisionAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Dashboards
            .Where(dashboard =>
                dashboard.Id == dashboardId
                && dashboard.OwnerId == ownerId)
            .Select(dashboard => (long?)dashboard.Revision)
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<PagedResult<GetDashboardsItem>> GetPageByOwnerAsync(
        GetDashboardsQuery query,
        CancellationToken cancellationToken)
    {
        var dashboards = _dbContext.Dashboards
            .AsNoTracking()
            .Where(item => item.OwnerId == query.OwnerId);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim()
                .Replace("\\", "\\\\")
                .Replace("%", "\\%")
                .Replace("_", "\\_");

            var pattern = $"%{term}%";
            dashboards = dashboards.Where(item => EF.Functions.ILike(item.Name, pattern, "\\"));
        }

        if (query.Updated.Length > 0)
        {
            var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
            var sevenDaysAgo = nowUtc.AddDays(-7);
            var thirtyDaysAgo = nowUtc.AddDays(-30);
            var lastWeek = query.Updated.Contains(LastUpdatedRange.Last7Days);
            var lastMonth = query.Updated.Contains(LastUpdatedRange.Days8To30);
            var older = query.Updated.Contains(LastUpdatedRange.OlderThan30Days);

            dashboards = dashboards.Where(item =>
                lastWeek && item.LastUpdatedAtUtc >= sevenDaysAgo && item.LastUpdatedAtUtc <= nowUtc
                || lastMonth && item.LastUpdatedAtUtc >= thirtyDaysAgo && item.LastUpdatedAtUtc < sevenDaysAgo
                || older && item.LastUpdatedAtUtc < thirtyDaysAgo
            );
        }

        var empty = query.Content.Contains(DashboardContentFilter.Empty);
        var populated = query.Content.Contains(DashboardContentFilter.ContainsWidgets);
        if (empty != populated)
        {
            dashboards = dashboards.Where(item =>
                _dbContext.Widgets.Any(widget => widget.DashboardId == item.Id) == populated);
        }

        if (query.DatasetIds.Length > 0)
        {
            var sources = _dbContext.Datasets
                .Where(dataset => dataset.OwnerId == query.OwnerId && query.DatasetIds.Contains(dataset.Id))
                .Select(dataset => (Guid?)dataset.Id);

            dashboards = dashboards.Where(item => _dbContext.Widgets.Any(widget =>
                widget.DashboardId == item.Id && widget.DatasetId.HasValue && sources.Contains(widget.DatasetId)));
        }

        var totalCount = await dashboards.CountAsync(cancellationToken);
        var pagination = Pagination.Calculate(query.Pagination, totalCount);
        var items = dashboards.Select(item => new
        {
            item.Id,
            item.Name,
            item.CreatedAtUtc,
            item.LastUpdatedAtUtc,
            item.VisualRevision,
            item.ThumbnailPublicationId,
            WidgetCount = _dbContext.Widgets.Count(widget => widget.DashboardId == item.Id)
        });

        var ordered = query.Sort switch
        {
            DashboardSort.LastUpdated => items.OrderBy(item => item.LastUpdatedAtUtc == null)
                .ThenByDescending(item => item.LastUpdatedAtUtc),
            DashboardSort.Newest => items.OrderByDescending(item => item.CreatedAtUtc),
            DashboardSort.Oldest => items.OrderBy(item => item.CreatedAtUtc),
            DashboardSort.NameAscending => items.OrderBy(item => item.Name),
            DashboardSort.NameDescending => items.OrderByDescending(item => item.Name),
            DashboardSort.MostWidgets => items.OrderByDescending(item => item.WidgetCount),
            DashboardSort.FewestWidgets => items.OrderBy(item => item.WidgetCount),
            _ => throw new ArgumentOutOfRangeException(nameof(query.Sort))
        };

        var page = await ordered.ThenBy(item => item.Id)
            .Skip(pagination.Skip)
            .Take(pagination.PageSize)
            .Select(item => new GetDashboardsItem(
                item.Id,
                item.Name,
                item.CreatedAtUtc,
                item.LastUpdatedAtUtc,
                item.WidgetCount,
                item.VisualRevision,
                item.ThumbnailPublicationId
            ))
            .ToListAsync(cancellationToken);

        return new PagedResult<GetDashboardsItem>(
            page,
            pagination.Page,
            pagination.PageSize,
            totalCount,
            pagination.TotalPages
        );
    }
}
