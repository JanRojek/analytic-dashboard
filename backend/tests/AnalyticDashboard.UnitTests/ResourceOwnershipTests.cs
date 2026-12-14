using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.UnitTests;

public sealed class ResourceOwnershipTests
{
    [Fact]
    public void Constructors_ShouldRejectAnEmptyOwner()
    {
        Assert.Throws<ArgumentException>("ownerId", () => new Dataset(Guid.Empty, "Dataset"));
        Assert.Throws<ArgumentException>("ownerId", () => new Dashboard(Guid.Empty, "Dashboard"));
        Assert.Throws<ArgumentException>("ownerId", () => new ImportSession(
            Guid.Empty,
            ImportSourceFormat.Csv,
            "source.csv",
            12,
            DateTime.UtcNow,
            TimeSpan.FromHours(1)
        ));
    }
}
