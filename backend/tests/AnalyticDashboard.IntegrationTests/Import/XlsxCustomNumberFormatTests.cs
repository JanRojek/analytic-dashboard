using AnalyticDashboard.Infrastructure.Services.Import;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxCustomNumberFormatTests
{
    [Theory]
    [InlineData("General", "10", XlsxNumberFormatKind.Number)]
    [InlineData("0.00", "10", XlsxNumberFormatKind.Number)]
    [InlineData("#,##0.00", "10", XlsxNumberFormatKind.Number)]
    [InlineData("0.00%", "0.5", XlsxNumberFormatKind.Number)]
    [InlineData("0.00E+00", "10", XlsxNumberFormatKind.Number)]
    [InlineData("# ?/?", "1.5", XlsxNumberFormatKind.Number)]
    [InlineData("[$USD-409]0.00", "10", XlsxNumberFormatKind.Number)]
    [InlineData("@", "10", XlsxNumberFormatKind.Text)]
    [InlineData("yyyy-mm-dd", "45293", XlsxNumberFormatKind.Date)]
    [InlineData("dd/mm/yyyy", "45293", XlsxNumberFormatKind.Date)]
    [InlineData("dd.mm.yyyy", "45293", XlsxNumberFormatKind.Date)]
    [InlineData("mm", "45293", XlsxNumberFormatKind.Date)]
    [InlineData("mmm-yy", "45293", XlsxNumberFormatKind.Date)]
    [InlineData("yyyy-mm-dd hh:mm:ss", "45293.5", XlsxNumberFormatKind.DateTime)]
    [InlineData("hh:mm", "0.5", XlsxNumberFormatKind.Time)]
    [InlineData("hh:mm:ss", "0.5", XlsxNumberFormatKind.Time)]
    [InlineData("mm:ss", "0.5", XlsxNumberFormatKind.Time)]
    [InlineData("mmss.0", "0.5", XlsxNumberFormatKind.Time)]
    [InlineData("hh:mm:ss.000", "0.5", XlsxNumberFormatKind.Time)]
    [InlineData("h:mm AM/PM", "0.5", XlsxNumberFormatKind.Time)]
    [InlineData("h:mm A/P", "0.5", XlsxNumberFormatKind.Time)]
    [InlineData("[h]:mm", "1.5", XlsxNumberFormatKind.Duration)]
    [InlineData("[h]:mm:ss", "1.5", XlsxNumberFormatKind.Duration)]
    [InlineData("[mm]:ss", "1.5", XlsxNumberFormatKind.Duration)]
    [InlineData("[ss]", "1.5", XlsxNumberFormatKind.Duration)]
    [InlineData("[ss].000", "1.5", XlsxNumberFormatKind.Duration)]
    [InlineData("0 \"days\"", "10", XlsxNumberFormatKind.Number)]
    [InlineData(@"0 \d\m\y", "10", XlsxNumberFormatKind.Number)]
    [InlineData("[Red]0.00", "10", XlsxNumberFormatKind.Number)]
    [InlineData("[$-409]dd mmmm yyyy", "45293", XlsxNumberFormatKind.Date)]
    [InlineData("[$-415]dddd, d mmmm yyyy", "45293", XlsxNumberFormatKind.Date)]
    [InlineData("0 \"; yyyy\";yyyy-mm-dd", "2", XlsxNumberFormatKind.Number)]
    [InlineData("0;yyyy-mm-dd;0;@", "2", XlsxNumberFormatKind.Number)]
    [InlineData("0;yyyy-mm-dd;0;@", "-2", XlsxNumberFormatKind.Date)]
    [InlineData("0;yyyy-mm-dd;0;@", "0", XlsxNumberFormatKind.Number)]
    [InlineData("yyyy-mm-dd;0;h:mm;@", "0", XlsxNumberFormatKind.Time)]
    [InlineData("yyyy-mm-dd;[h]:mm;0", "-2", XlsxNumberFormatKind.Duration)]
    [InlineData("[>=1]yyyy-mm-dd;[Red]0.00", "1", XlsxNumberFormatKind.Date)]
    [InlineData("[>=1]yyyy-mm-dd;[Red]0.00", "0.75", XlsxNumberFormatKind.Number)]
    [InlineData("[>=1]yyyy-mm-dd;[<0]0.00;hh:mm", "0.5", XlsxNumberFormatKind.Time)]
    [InlineData("[>=1]yyyy-mm-dd;0", "1E2", XlsxNumberFormatKind.Date)]
    [InlineData("[>=1]yyyy-mm-dd;0", "1E-2", XlsxNumberFormatKind.Number)]
    [InlineData("[<0]0;hh:mm", "-1E2", XlsxNumberFormatKind.Number)]
    [InlineData("[=0]hh:mm;0", "-0.000", XlsxNumberFormatKind.Time)]
    [InlineData("0;@", "-5", XlsxNumberFormatKind.Number)]
    [InlineData(";;;", "10", XlsxNumberFormatKind.Number)]
    [InlineData("\"yyyy-mm-dd\"", "10", XlsxNumberFormatKind.Number)]
    public void Classify_ShouldRecognizeFormat(
        string format,
        string value,
        XlsxNumberFormatKind expected)
    {
        var plan = XlsxCustomNumberFormat.Parse(format);
        var result = plan.Classify(value);

        Assert.Equal(expected, result.Kind);
        Assert.Equal(XlsxNumberFormatIssue.None, result.Issue);
    }

    [Theory]
    [InlineData("0 \"days", XlsxNumberFormatIssue.InvalidFormat)]
    [InlineData("[h", XlsxNumberFormatIssue.InvalidFormat)]
    [InlineData("0;0;0;@;0", XlsxNumberFormatIssue.InvalidFormat)]
    [InlineData("[>=]yyyy-mm-dd;0", XlsxNumberFormatIssue.InvalidFormat)]
    [InlineData("[foo]0", XlsxNumberFormatIssue.UnsupportedFormat)]
    [InlineData("[$-411]ge.m.d", XlsxNumberFormatIssue.UnsupportedFormat)]
    [InlineData("[$-F800]", XlsxNumberFormatIssue.UnsupportedFormat)]
    [InlineData("yyyy-mm-dd 0", XlsxNumberFormatIssue.AmbiguousFormat)]
    [InlineData("[>1]yyyy-mm-dd", XlsxNumberFormatIssue.NoMatchingSection)]
    public void Classify_ShouldReportFormatIssue(
        string format,
        XlsxNumberFormatIssue expectedIssue)
    {
        var result = XlsxCustomNumberFormat
            .Parse(format)
            .Classify("0.5");

        Assert.Equal(XlsxNumberFormatKind.Unknown, result.Kind);
        Assert.Equal(expectedIssue, result.Issue);
    }

    [Fact]
    public void Classify_ShouldDetectPrecisionDependentAmbiguity()
    {
        var plan = XlsxCustomNumberFormat.Parse(
            "[>=2958466]0;yyyy-mm-dd");

        var result = plan.Classify("2958465.99999999999");

        Assert.Equal(XlsxNumberFormatKind.Unknown, result.Kind);

        Assert.Equal(XlsxNumberFormatIssue.AmbiguousFormat, result.Issue);
    }

    [Fact]
    public void Classify_ShouldReusePlanForDifferentValues()
    {
        var plan = XlsxCustomNumberFormat.Parse("yyyy-mm-dd;0;hh:mm;@");

        Assert.Equal(XlsxNumberFormatKind.Date, plan.Classify("45293").Kind);

        Assert.Equal(XlsxNumberFormatKind.Number, plan.Classify("-10").Kind);

        Assert.Equal(XlsxNumberFormatKind.Time, plan.Classify("0").Kind);
    }
}
