namespace AnalyticDashboard.Application.Dashboards.DeleteDashboard;

public abstract record DeleteDashboardResult
{
    public sealed record Success : DeleteDashboardResult;

    public sealed record NotFound : DeleteDashboardResult;
}
