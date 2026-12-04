namespace AnalyticDashboard.Application.Dashboards.CreateDashboard;

public sealed record CreateDashboardCommand(
    Guid OwnerId,
    string Name
);
