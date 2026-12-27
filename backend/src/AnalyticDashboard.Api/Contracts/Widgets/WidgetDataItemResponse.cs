namespace AnalyticDashboard.Api.Contracts.Widgets;

public sealed record WidgetDataItemResponse(
    string? Label,
    double Value,
    string? ExactValue = null,
    bool IsApproximate = false
);
