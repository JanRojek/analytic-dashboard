namespace AnalyticDashboard.Application.Dashboards.RenameDashboard;

public sealed record RenameDashboardCommand(Guid DashboardId, Guid OwnerId, string? Name);
