using AnalyticDashboard.Application.Dashboards.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace AnalyticDashboard.Infrastructure.Repositories;

public sealed class DashboardRepository : IDashboardRepository
{
    private readonly AppDbContext _dbContext;

    public DashboardRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task AddAsync(
        Dashboard dashboard,
        CancellationToken cancellationToken)
    {
        await _dbContext.Dashboards.AddAsync(
            dashboard,
            cancellationToken
        );

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<DashboardEditorSnapshot?> GetEditorSnapshotAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead,
            cancellationToken
        );

        var dashboard = await GetByIdAndOwnerAsync(
            dashboardId,
            ownerId,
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

    public async Task<Dashboard?> GetByIdAndOwnerAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Dashboards
            .Where(dashboard =>
                dashboard.Id == dashboardId
                && dashboard.OwnerId == ownerId)
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> DeleteByIdAndOwnerAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        var affectedRows = await _dbContext.Dashboards
            .Where(dashboard =>
                dashboard.Id == dashboardId
                && dashboard.OwnerId == ownerId)
            .ExecuteDeleteAsync(cancellationToken);

        return affectedRows == 1;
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

    public async Task<int> CountByOwnerAsync(
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Dashboards
            .Where(dashboard => dashboard.OwnerId == ownerId)
            .CountAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Dashboard>> GetPageByOwnerAsync(
        Guid ownerId,
        int skip,
        int take,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Dashboards
            .Where(dashboard => dashboard.OwnerId == ownerId)
            .AsNoTracking()
            .OrderByDescending(dashboard => dashboard.CreatedAtUtc)
            .ThenBy(dashboard => dashboard.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken);
    }
}
