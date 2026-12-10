namespace AnalyticDashboard.Application.Dashboards.DuplicateDashboard;

public abstract record DuplicateDashboardResult
{
    public sealed record Success(Guid Id) : DuplicateDashboardResult;

    public sealed record NotFound : DuplicateDashboardResult;

    public sealed record InvalidName(string Message) : DuplicateDashboardResult;
}
