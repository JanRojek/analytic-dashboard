using AnalyticDashboard.Infrastructure.Services.Import;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxNumberFormatClassifierTests
{
    [Theory]
    [InlineData(0, XlsxNumberFormatKind.Number)]
    [InlineData(9, XlsxNumberFormatKind.Number)]
    [InlineData(11, XlsxNumberFormatKind.Number)]
    [InlineData(14, XlsxNumberFormatKind.Date)]
    [InlineData(17, XlsxNumberFormatKind.Date)]
    [InlineData(18, XlsxNumberFormatKind.Time)]
    [InlineData(21, XlsxNumberFormatKind.Time)]
    [InlineData(22, XlsxNumberFormatKind.DateTime)]
    [InlineData(27, XlsxNumberFormatKind.Date)]
    [InlineData(32, XlsxNumberFormatKind.Time)]
    [InlineData(34, XlsxNumberFormatKind.Unknown)]
    [InlineData(37, XlsxNumberFormatKind.Number)]
    [InlineData(44, XlsxNumberFormatKind.Number)]
    [InlineData(45, XlsxNumberFormatKind.Time)]
    [InlineData(46, XlsxNumberFormatKind.Duration)]
    [InlineData(47, XlsxNumberFormatKind.Time)]
    [InlineData(48, XlsxNumberFormatKind.Number)]
    [InlineData(49, XlsxNumberFormatKind.Text)]
    [InlineData(52, XlsxNumberFormatKind.Unknown)]
    [InlineData(59, XlsxNumberFormatKind.Number)]
    [InlineData(71, XlsxNumberFormatKind.Date)]
    [InlineData(77, XlsxNumberFormatKind.DateTime)]
    [InlineData(79, XlsxNumberFormatKind.Duration)]
    [InlineData(164, XlsxNumberFormatKind.Unknown)]
    [InlineData(999, XlsxNumberFormatKind.Unknown)]
    public void ClassifyBuiltIn_ShouldReturnExpectedKind(
        uint formatId,
        XlsxNumberFormatKind expected)
    {
        Assert.Equal(
            expected,
            XlsxNumberFormatClassifier.ClassifyBuiltIn(formatId)
        );
    }
}
