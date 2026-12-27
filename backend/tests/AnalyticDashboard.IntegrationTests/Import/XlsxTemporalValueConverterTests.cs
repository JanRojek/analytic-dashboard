using AnalyticDashboard.Infrastructure.Services.Import;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxTemporalValueConverterTests
{
    [Theory]
    [InlineData("1", false, "1900-01-01")]
    [InlineData("59", false, "1900-02-28")]
    [InlineData("61", false, "1900-03-01")]
    [InlineData("45293", false, "2024-01-02")]
    [InlineData("0", true, "1904-01-01")]
    [InlineData("59", true, "1904-02-29")]
    [InlineData("60", true, "1904-03-01")]
    [InlineData("43831", true, "2024-01-02")]
    [InlineData("2958465", false, "9999-12-31")]
    [InlineData("2957003", true, "9999-12-31")]
    public void Convert_ShouldSupportBothDateSystems(
        string rawValue,
        bool uses1904DateSystem,
        string expected)
    {
        var result = XlsxTemporalValueConverter.Convert(
            rawValue,
            XlsxNumberFormatKind.Date,
            uses1904DateSystem
        );

        Assert.Equal(XlsxTemporalConversionIssue.None, result.Issue);
        Assert.Equal(XlsxNumberFormatKind.Date, result.Kind);
        Assert.Equal(expected, result.CandidateValue);
        Assert.Equal(rawValue, result.RawValue);
    }

    [Theory]
    [InlineData("45293.5", "2024-01-02T12:00:00.000000")]
    [InlineData("45293.125", "2024-01-02T03:00:00.000000")]
    [InlineData("4.52935E4", "2024-01-02T12:00:00.000000")]
    [InlineData("45293.500001428888888889", "2024-01-02T12:00:00.123456")]
    [InlineData("2958465.99999999999", "9999-12-31T23:59:59.999999")]
    public void Convert_ShouldPreserveHiddenTime(
        string rawValue,
        string expected)
    {
        var result = XlsxTemporalValueConverter.Convert(
            rawValue,
            XlsxNumberFormatKind.Date,
            false
        );

        Assert.Equal(XlsxTemporalConversionIssue.None, result.Issue);
        Assert.Equal(XlsxNumberFormatKind.DateTime, result.Kind);
        Assert.Equal(expected, result.CandidateValue);
    }

    [Fact]
    public void Convert_ShouldPreserveDateTimeKindAtMidnight()
    {
        var result = XlsxTemporalValueConverter.Convert(
            "45293",
            XlsxNumberFormatKind.DateTime,
            false
        );

        Assert.Equal(XlsxTemporalConversionIssue.None, result.Issue);
        Assert.Equal(XlsxNumberFormatKind.DateTime, result.Kind);
        Assert.Equal("2024-01-02T00:00:00.000000", result.CandidateValue);
    }

    [Theory]
    [InlineData("0", "00:00:00.000000")]
    [InlineData("0.5", "12:00:00.000000")]
    [InlineData("0.75", "18:00:00.000000")]
    [InlineData("0.000011574074074074074", "00:00:01.000000")]
    public void Convert_ShouldSupportTime(
        string rawValue,
        string expected)
    {
        var result = XlsxTemporalValueConverter.Convert(
            rawValue,
            XlsxNumberFormatKind.Time,
            false
        );

        Assert.Equal(XlsxTemporalConversionIssue.None, result.Issue);
        Assert.Equal(XlsxNumberFormatKind.Time, result.Kind);
        Assert.Equal(expected, result.CandidateValue);
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("1", "86400000000")]
    [InlineData("1.5", "129600000000")]
    [InlineData("-1.5", "-129600000000")]
    public void Convert_ShouldSupportSignedElapsedDuration(
        string rawValue,
        string expected)
    {
        var result = XlsxTemporalValueConverter.Convert(
            rawValue,
            XlsxNumberFormatKind.Duration,
            false
        );

        Assert.Equal(XlsxTemporalConversionIssue.None, result.Issue);
        Assert.Equal(XlsxNumberFormatKind.Duration, result.Kind);
        Assert.Equal(expected, result.CandidateValue);
    }

    [Theory]
    [InlineData("60")]
    [InlineData("60.5")]
    [InlineData("60.9999999999")]
    public void Convert_ShouldDetectNonexistentExcelDate(string rawValue)
    {
        var result = XlsxTemporalValueConverter.Convert(
            rawValue,
            XlsxNumberFormatKind.Date,
            false
        );

        Assert.Equal(XlsxTemporalConversionIssue.NonexistentExcelDate, result.Issue);

        Assert.Equal(rawValue, result.RawValue);
        Assert.Null(result.CandidateValue);
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("-1", true)]
    [InlineData("2958466", false)]
    [InlineData("2957004", true)]
    public void Convert_ShouldDetectInvalidCalendarDate(
        string rawValue,
        bool uses1904DateSystem)
    {
        var result = XlsxTemporalValueConverter.Convert(
            rawValue,
            XlsxNumberFormatKind.Date,
            uses1904DateSystem
        );

        Assert.Equal(XlsxTemporalConversionIssue.InvalidCalendarDate, result.Issue);

        Assert.Null(result.CandidateValue);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("1.5")]
    [InlineData("-0.5")]
    public void Convert_ShouldNotDiscardWholeDays(string rawValue)
    {
        var result = XlsxTemporalValueConverter.Convert(
            rawValue,
            XlsxNumberFormatKind.Time,
            false
        );

        Assert.Equal(XlsxTemporalConversionIssue.TimeOutsideDay, result.Issue);

        Assert.Null(result.CandidateValue);
    }

    [Theory]
    [InlineData("0.000000000001", "0")]
    [InlineData("0.00000000001", "1")]
    [InlineData("0.00000000015625", "14")]
    [InlineData("0.00000000046875", "40")]
    [InlineData("-0.00000000015625", "-14")]
    public void Convert_ShouldReportPrecisionLoss(
        string rawValue,
        string expectedCandidate)
    {
        var result = XlsxTemporalValueConverter.Convert(
            rawValue,
            XlsxNumberFormatKind.Duration,
            false
        );

        Assert.Equal(XlsxTemporalConversionIssue.PrecisionLoss, result.Issue);

        Assert.Equal(rawValue, result.RawValue);
        Assert.Equal(expectedCandidate, result.CandidateValue);
    }

    [Fact]
    public void Convert_ShouldNotRoundToNextDay()
    {
        var result = XlsxTemporalValueConverter.Convert(
            "59.99999999999999999",
            XlsxNumberFormatKind.DateTime,
            false
        );

        Assert.Equal(XlsxTemporalConversionIssue.PrecisionLoss, result.Issue);

        Assert.Null(result.CandidateValue);
    }

    [Theory]
    [InlineData("106751992")]
    [InlineData("-106751992")]
    public void Convert_ShouldDetectDurationOverflow(string rawValue)
    {
        var result = XlsxTemporalValueConverter.Convert(
            rawValue,
            XlsxNumberFormatKind.Duration,
            false
        );

        Assert.Equal(XlsxTemporalConversionIssue.DurationOutOfRange, result.Issue);

        Assert.Null(result.CandidateValue);
    }
}
