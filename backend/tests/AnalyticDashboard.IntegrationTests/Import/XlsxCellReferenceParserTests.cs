using AnalyticDashboard.Infrastructure.Services.Import;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxCellReferenceParserTests
{
    [Theory]
    [InlineData("A1", 1, 1)]
    [InlineData("Z10", 10, 26)]
    [InlineData("AA12", 12, 27)]
    [InlineData("AB12", 12, 28)]
    [InlineData("BA1", 1, 53)]
    [InlineData("ab12", 12, 28)]
    [InlineData("XFD1048576", 1048576, 16384)]
    public void Parse_ShouldReturnCellCoordinates(
        string reference,
        int row,
        int column)
    {
        Assert.Equal(
            (row, column),
            XlsxCellReferenceParser.Parse(reference)
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("1A")]
    [InlineData("A0")]
    [InlineData("XFE1")]
    [InlineData("A1048577")]
    [InlineData("A-1")]
    [InlineData("A1B")]
    [InlineData("$A$1")]
    [InlineData("AAAAAAAAAAAA1")]
    [InlineData("A99999999999999")]
    public void Parse_ShouldRejectInvalidReference(string? reference)
    {
        Assert.Throws<InvalidDataException>(() => XlsxCellReferenceParser.Parse(reference));
    }
}
