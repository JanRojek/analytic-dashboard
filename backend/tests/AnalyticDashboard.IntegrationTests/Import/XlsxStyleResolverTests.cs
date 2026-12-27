using AnalyticDashboard.Infrastructure.Services.Import;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxStyleResolverTests
{
    [Theory]
    [InlineData(0u, XlsxNumberFormatKind.Number)]
    [InlineData(14u, XlsxNumberFormatKind.Date)]
    [InlineData(22u, XlsxNumberFormatKind.DateTime)]
    [InlineData(46u, XlsxNumberFormatKind.Duration)]
    public void Classify_ShouldResolveBuiltInFormat(
        uint formatId,
        XlsxNumberFormatKind expected)
    {
        var resolver = new XlsxStyleResolver(
            new Stylesheet(
                new CellFormats(
                    new CellFormat { NumberFormatId = formatId })));

        var result = resolver.Classify(0, "45293");

        Assert.Equal(expected, result.Kind);
        Assert.Equal(XlsxNumberFormatIssue.None, result.Issue);
    }

    [Fact]
    public void Classify_ShouldSupportWorkbookWithoutStyles()
    {
        var resolver = new XlsxStyleResolver(null);

        var result = resolver.Classify(null, "123");

        Assert.Equal(XlsxNumberFormatKind.Number, result.Kind);
        Assert.Equal(XlsxNumberFormatIssue.None, result.Issue);
    }

    [Fact]
    public void Classify_ShouldEvaluateCustomFormatForEachValue()
    {
        var resolver = new XlsxStyleResolver(
            new Stylesheet(
                new NumberingFormats(
                    new NumberingFormat
                    {
                        NumberFormatId = 164,
                        FormatCode = "[>=45000]yyyy-mm-dd;0"
                    }),
                new CellFormats(
                    new CellFormat { NumberFormatId = 164 })));

        Assert.Equal(
            XlsxNumberFormatKind.Date,
            resolver.Classify(0, "45293").Kind);

        Assert.Equal(
            XlsxNumberFormatKind.Number,
            resolver.Classify(0, "15").Kind);
    }

    [Fact]
    public void Classify_ShouldRejectUnknownStyleIndex()
    {
        var resolver = new XlsxStyleResolver(null);

        Assert.Equal(
            XlsxNumberFormatIssue.InvalidStyle,
            resolver.Classify(999, "123").Issue);
    }

    [Fact]
    public void Classify_ShouldDetectMissingCustomFormat()
    {
        var resolver = new XlsxStyleResolver(
            new Stylesheet(
                new CellFormats(
                    new CellFormat { NumberFormatId = 299 })));

        Assert.Equal(
            XlsxNumberFormatIssue.MissingNumberFormat,
            resolver.Classify(0, "123").Issue);
    }

    [Fact]
    public void Classify_ShouldDetectDuplicateCustomFormat()
    {
        var resolver = new XlsxStyleResolver(
            new Stylesheet(
                new NumberingFormats(
                    new NumberingFormat
                    {
                        NumberFormatId = 164,
                        FormatCode = "yyyy-mm-dd"
                    },
                    new NumberingFormat
                    {
                        NumberFormatId = 164,
                        FormatCode = "0.00"
                    }),
                new CellFormats(
                    new CellFormat { NumberFormatId = 164 })));

        Assert.Equal(
            XlsxNumberFormatIssue.DuplicateNumberFormat,
            resolver.Classify(0, "123").Issue);
    }

    [Theory]
    [InlineData(null, XlsxNumberFormatIssue.None)]
    [InlineData(true, XlsxNumberFormatIssue.None)]
    [InlineData(false, XlsxNumberFormatIssue.AmbiguousStyle)]
    public void Classify_ShouldRespectEffectiveCellFormat(
        bool? applyNumberFormat,
        XlsxNumberFormatIssue expectedIssue)
    {
        var style = new CellFormat
        {
            NumberFormatId = 0,
            FormatId = 0
        };

        if (applyNumberFormat is { } apply)
        {
            style.ApplyNumberFormat = apply;
        }

        var resolver = new XlsxStyleResolver(
            new Stylesheet(
                new CellStyleFormats(
                    new CellFormat { NumberFormatId = 14 }),
                new CellFormats(style)));

        var result = resolver.Classify(0, "45293");

        Assert.Equal(expectedIssue, result.Issue);

        if (expectedIssue == XlsxNumberFormatIssue.None)
        {
            Assert.Equal(XlsxNumberFormatKind.Number, result.Kind);
        }
    }

    [Fact]
    public void Classify_ShouldDetectInvalidParentStyle()
    {
        var resolver = new XlsxStyleResolver(
            new Stylesheet(
                new CellStyleFormats(
                    new CellFormat { NumberFormatId = 0 }),
                new CellFormats(
                    new CellFormat
                    {
                        NumberFormatId = 14,
                        FormatId = 777
                    })));

        Assert.Equal(
            XlsxNumberFormatIssue.InvalidStyle,
            resolver.Classify(0, "45293").Issue);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Classify_ShouldDetectAmbiguousImplicitStyle(
        bool useRowStyle)
    {
        var resolver = new XlsxStyleResolver(
            new Stylesheet(
                new CellFormats(
                    new CellFormat { NumberFormatId = 0 },
                    new CellFormat { NumberFormatId = 14 })));

        var result = resolver.Classify(
            null,
            "45293",
            rowStyleIndex: useRowStyle ? 1u : null,
            columnStyleIndex: useRowStyle ? null : 1u);

        Assert.Equal(
            XlsxNumberFormatIssue.AmbiguousStyle,
            result.Issue);
    }

    [Fact]
    public void Classify_ShouldRespectExplicitDefaultStyle()
    {
        var resolver = new XlsxStyleResolver(
            new Stylesheet(
                new CellFormats(
                    new CellFormat { NumberFormatId = 0 },
                    new CellFormat { NumberFormatId = 14 })));

        var result = resolver.Classify(
            0,
            "45293",
            rowStyleIndex: 1,
            columnStyleIndex: 1);

        Assert.Equal(XlsxNumberFormatKind.Number, result.Kind);
        Assert.Equal(XlsxNumberFormatIssue.None, result.Issue);
    }
}
