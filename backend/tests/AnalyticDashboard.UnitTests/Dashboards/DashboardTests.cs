using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.UnitTests.Dashboards;

public sealed class DashboardTests
{
    [Fact]
    public void Rename_UpdatesDateOnlyWhenNormalizedNameChanges()
    {
        var dashboard = new Dashboard(Guid.NewGuid(), "Original");
        Assert.Equal(dashboard.CreatedAtUtc, dashboard.LastUpdatedAtUtc);

        var previousUpdate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        dashboard.MarkUpdated(previousUpdate);

        dashboard.Rename(" Original ");
        Assert.Equal("Original", dashboard.Name);
        Assert.Equal(previousUpdate, dashboard.LastUpdatedAtUtc);

        dashboard.Rename(" Updated ");
        Assert.Equal("Updated", dashboard.Name);
        Assert.True(dashboard.LastUpdatedAtUtc > previousUpdate);
        Assert.Equal(0L, dashboard.Revision);
    }
}
