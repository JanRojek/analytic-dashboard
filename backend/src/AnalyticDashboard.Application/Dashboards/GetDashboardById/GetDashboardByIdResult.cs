namespace AnalyticDashboard.Application.Dashboards.GetDashboardById;

public abstract record GetDashboardByIdResult
{
    public sealed record Found(
        Guid Id,
        string Name,
        long Revision,
        DateTime CreatedAtUtc,
        DateTime? LastUpdatedAtUtc,
        int WidgetCount,
        IReadOnlyList<DashboardDatasetItem> Datasets
    ) : GetDashboardByIdResult;

    public sealed record NotFound : GetDashboardByIdResult;
}
