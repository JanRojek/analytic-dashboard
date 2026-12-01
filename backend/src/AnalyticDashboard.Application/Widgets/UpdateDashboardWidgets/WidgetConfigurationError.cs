namespace AnalyticDashboard.Application.Widgets.UpdateDashboardWidgets;

public sealed record WidgetConfigurationError(
    Guid WidgetId,
    string Reason
);
