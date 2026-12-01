namespace AnalyticDashboard.Application.Widgets.GetWidgets;

public abstract record GetWidgetsResult
{
    public sealed record Success(
        IReadOnlyList<GetWidgetsItem> Items
    ) : GetWidgetsResult;

    public sealed record NotFound : GetWidgetsResult;
}
