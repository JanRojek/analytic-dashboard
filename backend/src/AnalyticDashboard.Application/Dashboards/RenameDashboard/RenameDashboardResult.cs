namespace AnalyticDashboard.Application.Dashboards.RenameDashboard;

public abstract record RenameDashboardResult
{
    public sealed record Success : RenameDashboardResult;

    public sealed record NotFound : RenameDashboardResult;

    public sealed record InvalidName(string Message) : RenameDashboardResult;
}
