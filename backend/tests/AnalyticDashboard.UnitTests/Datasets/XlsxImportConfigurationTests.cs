using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.UnitTests.Datasets;

public sealed class XlsxImportConfigurationTests
{
    [Fact]
    public void Range_ShouldCalculateInclusiveDimensions()
    {
        var range = new XlsxCellRange(4, 20, 2, 5);

        Assert.Equal(17, range.RowCount);
        Assert.Equal(4, range.ColumnCount);
    }

    [Theory]
    [InlineData(0, 10, 1, 5)]
    [InlineData(1, 1048577, 1, 5)]
    [InlineData(1, 10, 0, 5)]
    [InlineData(1, 10, 1, 16385)]
    public void Range_ShouldRejectInvalidCoordinates(
        int startRow, int endRow,
        int startColumn, int endColumn)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new XlsxCellRange(
            startRow, endRow,
            startColumn, endColumn)
        );
    }

    [Theory]
    [InlineData(10, 1, 1, 5)]
    [InlineData(1, 10, 5, 1)]
    public void Range_ShouldRejectReversedCoordinates(
        int startRow, int endRow,
        int startColumn, int endColumn)
    {
        Assert.Throws<ArgumentException>(() => new XlsxCellRange(
            startRow, endRow,
            startColumn, endColumn)
        );
    }

    [Theory]
    [InlineData(ImportSourceFormat.Xlsx, true)]
    [InlineData(ImportSourceFormat.Csv, false)]
    [InlineData(ImportSourceFormat.Tsv, false)]
    public void Configuration_ShouldSupportExpectedFormat(
        ImportSourceFormat format, bool expected)
    {
        var configuration = new XlsxImportConfiguration(
            "Sales",
            new XlsxCellRange(1, 10, 1, 5),
            true
        );

        Assert.Equal(
            expected,
            configuration.SupportsSourceFormat(format)
        );
    }
}
