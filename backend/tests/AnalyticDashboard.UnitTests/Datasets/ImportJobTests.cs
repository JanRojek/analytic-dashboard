using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.UnitTests.Datasets;

public sealed class ImportJobTests
{
    [Fact]
    public void CreateValidated_ShouldRejectUnsupportedSourceFormat()
    {
        var plan = new DelimitedTextImportPlan(
            new DelimitedTextImportConfiguration(',', CsvFileEncoding.Utf8, true, '"', '"', false),
            [new("Value", "BIGINT")],
            validatedRowCount: 1
        );

        Assert.Throws<ArgumentOutOfRangeException>(() => ImportJob.CreateValidated(
            (ImportSourceFormat)999,
            Guid.NewGuid(),
            "sales.csv",
            $"tests/import-jobs/{Guid.NewGuid():N}/source.csv",
            plan
        ));
    }
}
