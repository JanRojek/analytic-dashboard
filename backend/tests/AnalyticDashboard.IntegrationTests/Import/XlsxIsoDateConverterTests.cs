using AnalyticDashboard.Infrastructure.Services.Import;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxIsoDateConverterTests
{
    [Theory]
    [InlineData("2024-01-02", XlsxNumberFormatKind.Date, "2024-01-02")]
    [InlineData("1850-01-01", XlsxNumberFormatKind.Date, "1850-01-01")]
    [InlineData("2024-02-29", XlsxNumberFormatKind.Date, "2024-02-29")]
    [InlineData("12:30", XlsxNumberFormatKind.Time, "12:30:00.000000")]
    [InlineData("12:30:15", XlsxNumberFormatKind.Time, "12:30:15.000000")]
    [InlineData("12:30:15,123", XlsxNumberFormatKind.Time, "12:30:15.123000")]
    [InlineData(
        "2024-01-02T12:30:00",
        XlsxNumberFormatKind.DateTime,
        "2024-01-02T12:30:00.000000"
    )]
    [InlineData(
        "2024-01-02T12:30:00.123456000",
        XlsxNumberFormatKind.DateTime,
        "2024-01-02T12:30:00.123456"
    )]
    public void Convert_ShouldSupportIsoValues(
        string rawValue,
        XlsxNumberFormatKind expectedKind,
        string expectedValue)
    {
        var result = XlsxIsoDateConverter.Convert(rawValue);

        Assert.Equal(XlsxTemporalConversionIssue.None, result.Issue);
        Assert.Equal(expectedKind, result.Kind);
        Assert.Equal(expectedValue, result.CandidateValue);
        Assert.Equal(rawValue, result.RawValue);
        Assert.Null(result.OriginalUtcOffset);
    }

    [Theory]
    [InlineData(
        "2024-01-02T12:30:00Z",
        "2024-01-02T12:30:00.000000Z",
        "Z",
        XlsxTemporalConversionIssue.None
    )]
    [InlineData(
        "2024-01-02T12:30:00+00:00",
        "2024-01-02T12:30:00.000000Z",
        "+00:00",
        XlsxTemporalConversionIssue.None
    )]
    [InlineData(
        "2024-01-02T12:30:00+02:00",
        "2024-01-02T10:30:00.000000Z",
        "+02:00",
        XlsxTemporalConversionIssue.OffsetNormalizationRequired
    )]
    [InlineData(
        "2024-01-02T01:00:00+02:00",
        "2024-01-01T23:00:00.000000Z",
        "+02:00",
        XlsxTemporalConversionIssue.OffsetNormalizationRequired
    )]
    [InlineData("2024-01-02T23:00:00-03:00",
        "2024-01-03T02:00:00.000000Z",
        "-03:00",
        XlsxTemporalConversionIssue.OffsetNormalizationRequired
    )]
    public void Convert_ShouldPreserveOffsetInformation(
        string rawValue,
        string expectedValue,
        string expectedOffset,
        XlsxTemporalConversionIssue expectedIssue)
    {
        var result = XlsxIsoDateConverter.Convert(rawValue);

        Assert.Equal(expectedIssue, result.Issue);
        Assert.Equal(XlsxNumberFormatKind.DateTime, result.Kind);
        Assert.Equal(expectedValue, result.CandidateValue);
        Assert.Equal(expectedOffset, result.OriginalUtcOffset);
        Assert.Equal(rawValue, result.RawValue);
    }

    [Theory]
    [InlineData("12:30:00.1234567", "12:30:00.123457")]
    [InlineData("12:30:00.1234565", "12:30:00.123456")]
    [InlineData("12:30:00.1234575", "12:30:00.123458")]
    [InlineData("12:30:00.9999999", "12:30:01.000000")]
    public void Convert_ShouldReportPrecisionLoss(
        string rawValue,
        string expectedCandidate)
    {
        var result = XlsxIsoDateConverter.Convert(rawValue);

        Assert.Equal(XlsxTemporalConversionIssue.PrecisionLoss, result.Issue);

        Assert.Equal(expectedCandidate, result.CandidateValue);
        Assert.Equal(rawValue, result.RawValue);
    }

    [Fact]
    public void Convert_ShouldReportBothPrecisionAndOffsetIssues()
    {
        var result = XlsxIsoDateConverter.Convert("2024-01-02T12:30:00.1234567+02:00");

        Assert.Equal(
            XlsxTemporalConversionIssue.PrecisionLoss | XlsxTemporalConversionIssue.OffsetNormalizationRequired,
            result.Issue
        );

        Assert.Equal("2024-01-02T10:30:00.123457Z", result.CandidateValue);
    }

    [Fact]
    public void Convert_ShouldNotRoundToNextDay()
    {
        var result = XlsxIsoDateConverter.Convert("2024-01-02T23:59:59.9999999");

        Assert.Equal(XlsxTemporalConversionIssue.PrecisionLoss, result.Issue);

        Assert.Null(result.CandidateValue);
    }

    [Theory]
    [InlineData("2024-02-30")]
    [InlineData("1900-02-29")]
    [InlineData("25:00:00")]
    [InlineData("12:60:00")]
    public void Convert_ShouldDetectInvalidValues(string rawValue)
    {
        var result = XlsxIsoDateConverter.Convert(rawValue);

        Assert.Equal(XlsxTemporalConversionIssue.InvalidIsoValue, result.Issue);

        Assert.Null(result.CandidateValue);
        Assert.Equal(rawValue, result.RawValue);
    }

    [Theory]
    [InlineData("12:30:00Z")]
    [InlineData("2024-01-02T12:30:00+14:30")]
    [InlineData("2024-01-02T12:30:00-00:00")]
    public void Convert_ShouldDetectUnsupportedOffsets(string rawValue)
    {
        var result = XlsxIsoDateConverter.Convert(rawValue);

        Assert.Equal(XlsxTemporalConversionIssue.UnsupportedUtcOffset, result.Issue);

        Assert.Null(result.CandidateValue);
        Assert.Equal(rawValue, result.RawValue);
    }
}
