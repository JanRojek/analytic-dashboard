using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.UnitTests.Datasets;

public sealed class ImportJobTests
{
    [Fact]
    public void Constructor_ShouldRejectUnsupportedSourceFormat()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImportJob(
            (ImportSourceFormat)999,
            Guid.NewGuid(),
            "sales.csv",
            $"tests/import-jobs/{Guid.NewGuid():N}/source.csv"
        ));
    }
}
