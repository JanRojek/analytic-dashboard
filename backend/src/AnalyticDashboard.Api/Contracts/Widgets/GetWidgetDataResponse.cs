using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Api.Contracts.Widgets;

public sealed record GetWidgetDataResponse(
    Guid WidgetId,
    WidgetType Type,
    string Title,
    IReadOnlyList<WidgetDataItemResponse> Items
);
