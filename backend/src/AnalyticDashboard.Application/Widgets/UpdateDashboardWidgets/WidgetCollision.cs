namespace AnalyticDashboard.Application.Widgets.UpdateDashboardWidgets;

public sealed record WidgetCollision(
    Guid FirstWidgetId,
    Guid SecondWidgetId
);
