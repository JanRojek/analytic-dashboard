namespace AnalyticDashboard.Api.Contracts.Widgets;

public sealed record UpdateDashboardWidgetsRequest(
    IReadOnlyList<DashboardWidgetUpdateRequest?>? Widgets,
    long? ExpectedRevision
);
