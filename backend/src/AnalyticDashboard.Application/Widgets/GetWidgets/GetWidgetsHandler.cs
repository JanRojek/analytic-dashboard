using AnalyticDashboard.Application.Widgets.Persistence;

namespace AnalyticDashboard.Application.Widgets.GetWidgets;

public sealed class GetWidgetsHandler
{
    private readonly IWidgetRepository _widgetRepository;

    public GetWidgetsHandler(IWidgetRepository widgetRepository)
    {
        _widgetRepository = widgetRepository;
    }

    public async Task<GetWidgetsResult> HandleAsync(
        GetWidgetsQuery query,
        CancellationToken cancellationToken)
    {
        var widgets = await _widgetRepository.GetAllByDashboardProjectOwnerAsync(
            query.DashboardId,
            query.ProjectId,
            query.OwnerId,
            cancellationToken
        );

        if (widgets is null)
        {
            return new GetWidgetsResult.NotFound();
        }

        var items = widgets.Select(widget => new GetWidgetsItem(
            widget.Id,
            widget.DashboardId,
            widget.DatasetId,
            widget.Type,
            widget.Title,
            widget.GroupByColumn,
            widget.MeasureColumn,
            widget.Aggregation,
            new GetWidgetsLayout(
                widget.Layout.X,
                widget.Layout.Y,
                widget.Layout.Width,
                widget.Layout.Height
            ),
            widget.CreatedAtUtc
        )).ToList();

        return new GetWidgetsResult.Success(items);
    }
}
