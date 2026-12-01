namespace AnalyticDashboard.Api.Contracts.Dashboards;

public sealed record WidgetSnapshotLayoutResponse(
    int X,
    int Y,
    int Width,
    int Height
);
