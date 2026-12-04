using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Widgets.Persistence;

public interface IWidgetRepository
{
    void StageAdd(Widget widget);

    Task<IReadOnlyList<Widget>?> GetAllByDashboardAndOwnerAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    Task<IReadOnlyList<Widget>> GetAllForUpdateAsync(
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    Task<Widget?> GetByIdAndDashboardAndOwnerAsync(
        Guid widgetId,
        Guid dashboardId,
        Guid ownerId,
        CancellationToken cancellationToken
    );

    void StageRemove(Widget widget);
}
