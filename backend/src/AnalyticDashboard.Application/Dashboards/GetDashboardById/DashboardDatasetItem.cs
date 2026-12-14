using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Dashboards.GetDashboardById;

public sealed record DashboardDatasetItem(Guid Id, string Name, ImportSourceFormat? SourceFormat);
