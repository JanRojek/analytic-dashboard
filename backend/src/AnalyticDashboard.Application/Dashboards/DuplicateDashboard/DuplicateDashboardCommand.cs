namespace AnalyticDashboard.Application.Dashboards.DuplicateDashboard;

public sealed record DuplicateDashboardCommand(Guid DashboardId, Guid OwnerId, string? Name);
