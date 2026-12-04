namespace AnalyticDashboard.Application.Widgets.UpdateDashboardWidgets;

public sealed record UpdateDashboardWidgetsCommand(
    Guid DashboardId,
    Guid OwnerId,
    IReadOnlyList<DashboardWidgetUpdate> Widgets,
    long ExpectedRevision
);
