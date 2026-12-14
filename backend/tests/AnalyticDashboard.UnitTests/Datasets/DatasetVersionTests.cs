using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.UnitTests.Datasets;

public sealed class DatasetVersionTests
{
    [Fact]
    public void Constructor_ShouldRejectUnsupportedSourceFormat()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DatasetVersion(
            Guid.NewGuid(),
            1,
            (ImportSourceFormat)999,
            "sales.csv",
            256
        ));
    }
}
