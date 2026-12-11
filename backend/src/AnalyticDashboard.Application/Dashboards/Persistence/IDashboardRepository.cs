using AnalyticDashboard.Application.Common.Pagination;
using AnalyticDashboard.Application.Dashboards.GetDashboardById;
using AnalyticDashboard.Application.Dashboards.GetDashboards;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Dashboards.Persistence;

public interface IDashboardRepository
{
    void StageAdd(Dashboard dashboard);

    void InvalidateThumbnail(Dashboard dashboard);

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

    Task<GetDashboardByIdResult.Found?> GetDetailsAsync(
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
