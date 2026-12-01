namespace AnalyticDashboard.Application.Dashboards.GetDashboardById;

public abstract record GetDashboardByIdResult
{
    public sealed record Found(
        Guid Id,
        Guid ProjectId,
        string Name,
        long Revision,
        DateTime CreatedAtUtc
    ) : GetDashboardByIdResult;

    public sealed record NotFound : GetDashboardByIdResult;
}
