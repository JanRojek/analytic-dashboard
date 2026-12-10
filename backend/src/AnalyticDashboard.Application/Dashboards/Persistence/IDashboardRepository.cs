using AnalyticDashboard.Application.Common.Pagination;
using AnalyticDashboard.Application.Dashboards.GetDashboards;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Dashboards.Persistence;

public interface IDashboardRepository
{
    Task AddAsync(
        Dashboard dashboard,
        CancellationToken cancellationToken
    );

    Task<DashboardEditorSnapshot?> GetEditorSnapshotAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    Task<Dashboard?> GetForUpdateByIdAndOwnerAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    Task<Dashboard?> GetByIdAndOwnerAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    Task<bool> DeleteByIdAndOwnerAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    Task<long?> GetDashboardCurrentRevisionAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    Task<PagedResult<GetDashboardsItem>> GetPageByOwnerAsync(
        GetDashboardsQuery query,
        CancellationToken cancellationToken
    );
}
