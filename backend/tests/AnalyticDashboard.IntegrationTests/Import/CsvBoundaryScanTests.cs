using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class CsvBoundaryScanTests
{
    [Theory]
    [InlineData("a,b\r\nc,d", false, false, "EndOfSource", 2)]
    [InlineData("a,b\r\nc,d", true, false, "EndOfSample", 1)]
    [InlineData("a,b\r\nc,d\r", true, false, "EndOfSample", 1)]
    [InlineData("a,b\r\nc,d", false, true, "Stopped", 1)]
    [InlineData("a,b\r\nc,\"open", false, false, "UncertainBoundary", 1)]
    [InlineData("a,b\r\nc,\"open", true, false, "EndOfSample", 1)]
    public async Task Scan_ShouldDistinguishEndOfSourceFromPartialScans(
        string text, bool isPrefix, bool stop, string expected, int expectedRecords)
    {
        using var reader = new StringReader(text);
        var records = 0;
        var configuration = new DelimitedTextImportConfiguration(',', CsvFileEncoding.Utf8, false, '"', '"', true);

        var result = await CsvStructureInspector.ScanRecordBoundariesAsync(
            reader,
            configuration,
            _ =>
            {
                records++;
                return !stop;
            },
            TestContext.Current.CancellationToken,
            isPrefix: isPrefix
        );

        Assert.Equal(expected, result.ToString());
        Assert.Equal(expectedRecords, records);
    }
}
