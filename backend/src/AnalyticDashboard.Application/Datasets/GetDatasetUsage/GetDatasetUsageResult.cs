namespace AnalyticDashboard.Application.Datasets.GetDatasetUsage;

public abstract record GetDatasetUsageResult
{
    public sealed record Found(IReadOnlyList<Dashboard> Dashboards) : GetDatasetUsageResult;

    public sealed record NotFound : GetDatasetUsageResult;

    public sealed record Dashboard(Guid Id, string Name);
}
