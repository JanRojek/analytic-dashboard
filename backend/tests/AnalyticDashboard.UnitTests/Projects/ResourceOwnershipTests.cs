using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.UnitTests.Projects;

public sealed class ResourceOwnershipTests
{
    [Fact]
    public void Constructors_ShouldRejectAnEmptyOwner()
    {
        var projectId = Guid.NewGuid();

        Assert.Throws<ArgumentException>("ownerId", () => new Dataset(projectId, Guid.Empty, "Dataset"));
        Assert.Throws<ArgumentException>("ownerId", () => new Dashboard(projectId, Guid.Empty, "Dashboard"));
        Assert.Throws<ArgumentException>("ownerId", () => new ImportSession(
            projectId,
            Guid.Empty,
            "source.csv",
            12,
            DateTime.UtcNow,
            TimeSpan.FromHours(1)
        ));
    }
}
