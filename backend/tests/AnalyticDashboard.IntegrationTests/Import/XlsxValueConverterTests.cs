using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxValueConverterTests
{
    [Theory]
    [InlineData("12.0", "BIGINT", "12")]
    [InlineData("1e2", "INTEGER", "100")]
    [InlineData("-128", "TINYINT", "-128")]
    [InlineData("255", "UTINYINT", "255")]
    [InlineData("9223372036854775807", "BIGINT", "9223372036854775807")]
    [InlineData("-9223372036854775808", "BIGINT", "-9223372036854775808")]
    [InlineData("18446744073709551615", "UBIGINT", "18446744073709551615")]
    [InlineData("170141183460469231731687303715884105727", "VARCHAR", "170141183460469231731687303715884105727")]
    [InlineData("340282366920938463463374607431768211455", "VARCHAR", "340282366920938463463374607431768211455")]
    [InlineData("9007199254740993", "VARCHAR", "9007199254740993")]
    [InlineData("0.10000000000000001", "DOUBLE", "0.1")]
    [InlineData("0.10000000000000001", "FLOAT", "0.1")]
    [InlineData("0.10000000149011612", "FLOAT", "0.1")]
    [InlineData("-0.10000000149011612", "FLOAT", "-0.1")]
    [InlineData("123.4500", "DECIMAL(10,2)", "123.45")]
    [InlineData("0.10000000000000001", "DECIMAL(10,2)", "0.10")]
    [InlineData("0.1", "FLOAT", "0.1")]
    [InlineData("0.5", "DOUBLE", "0.5")]
    [InlineData("0.5", "FLOAT", "0.5")]
    public void Convert_ShouldPreserveSupportedNumericValues(string raw, string target, string expected)
    {
        var converted = XlsxValueConverter.Convert(CreateCell(XlsxCellValueKind.Number, raw), target);

        Assert.Null(converted.Issue);
        Assert.Equal(expected, converted.Value);
    }

    [Theory]
    [InlineData("2", "BOOLEAN", XlsxValidationIssueKind.TypeMismatch)]
    [InlineData("-1", "BOOLEAN", XlsxValidationIssueKind.TypeMismatch)]
    [InlineData("0.5", "BOOLEAN", XlsxValidationIssueKind.TypeMismatch)]
    [InlineData("128", "TINYINT", XlsxValidationIssueKind.NumericOutOfRange)]
    [InlineData("-1", "UINTEGER", XlsxValidationIssueKind.NumericOutOfRange)]
    [InlineData("9223372036854775808", "BIGINT", XlsxValidationIssueKind.NumericOutOfRange)]
    [InlineData("340282366920938463463374607431768211456", "UBIGINT", XlsxValidationIssueKind.NumericOutOfRange)]
    [InlineData("1e1000000000", "BIGINT", XlsxValidationIssueKind.NumericOutOfRange)]
    [InlineData("1.5", "INTEGER", XlsxValidationIssueKind.NumericPrecisionLoss)]
    [InlineData("-0", "BIGINT", XlsxValidationIssueKind.NumericPrecisionLoss)]
    [InlineData("9007199254740993", "DOUBLE", XlsxValidationIssueKind.NumericPrecisionLoss)]
    [InlineData("16777217", "FLOAT", XlsxValidationIssueKind.NumericPrecisionLoss)]
    [InlineData("0.100000001", "FLOAT", XlsxValidationIssueKind.NumericPrecisionLoss)]
    [InlineData("1e-400", "DOUBLE", XlsxValidationIssueKind.NumericPrecisionLoss)]
    [InlineData("0.10000000000000000001", "DOUBLE", XlsxValidationIssueKind.NumericPrecisionLoss)]
    [InlineData("1e100", "FLOAT", XlsxValidationIssueKind.NumericOutOfRange)]
    public void Convert_ShouldRejectNumericOverflowOrPrecisionLoss(
        string raw,
        string target,
        XlsxValidationIssueKind expected)
    {
        var converted = XlsxValueConverter.Convert(CreateCell(XlsxCellValueKind.Number, raw), target);

        Assert.Equal(expected, converted.Issue);
        Assert.Null(converted.Value);
    }

    [Theory]
    [InlineData("0.10000000000000001", "DOUBLE")]
    [InlineData("0.10000000000000001", "DECIMAL(10,2)")]
    [InlineData("0.10000000149011612", "FLOAT")]
    [InlineData("0.100000001", "FLOAT")]
    public void Convert_ShouldNotTreatTextAsAnExcelBinaryNumber(string value, string type)
    {
        var converted = XlsxValueConverter.Convert(CreateCell(XlsxCellValueKind.Text, value), type);
        Assert.Equal(XlsxValidationIssueKind.NumericPrecisionLoss, converted.Issue);
    }

    [Theory]
    [InlineData("00012", "BIGINT", "12")]
    [InlineData(" 0.5 ", "DOUBLE", "0.5")]
    [InlineData("true", "BOOLEAN", "true")]
    [InlineData(" \tYeS\n", "BOOLEAN", "true")]
    [InlineData(" n ", "BOOLEAN", "false")]
    [InlineData(" 1.0 ", "BOOLEAN", "true")]
    [InlineData("99999999999999999999999999999999999999", "DECIMAL(38,0)", "99999999999999999999999999999999999999")]
    [InlineData("0", "BOOLEAN", "false")]
    [InlineData("1.0", "BOOLEAN", "true")]
    [InlineData("1e0", "BOOLEAN", "true")]
    [InlineData("2024-01-02", "DATE", "2024-01-02")]
    [InlineData("2024-01-02", "TIMESTAMP", "2024-01-02T00:00:00.000000")]
    [InlineData("09:30", "TIME", "09:30:00.000000")]
    [InlineData("2024-01-02T10:20:30+01:00", "TIMESTAMPTZ", "2024-01-02T09:20:30.000000Z")]
    [InlineData("1969-12-31T23:59:59.999999999", "TIMESTAMP_NS", "-1")]
    [InlineData("31.12.2024", "DATE", "2024-12-31")]
    public void Convert_ShouldInterpretExplicitlySelectedTypesForText(
        string raw,
        string target,
        string expected)
    {
        var converted = XlsxValueConverter.Convert(CreateCell(XlsxCellValueKind.Text, raw), target);

        Assert.Null(converted.Issue);
        Assert.Equal(expected, converted.Value);
    }

    [Theory]
    [InlineData("2024-01-02T10:20:30.123456", "TIMESTAMP_MS", XlsxValidationIssueKind.TemporalPrecisionLoss)]
    [InlineData("2024-01-02T10:20:30.123456", "DATE", XlsxValidationIssueKind.TimeComponentNotAllowed)]
    [InlineData("2024-01-02T10:20:30", "TIMESTAMPTZ", XlsxValidationIssueKind.MissingUtcOffset)]
    [InlineData("2024-01-02T10:20:30Z", "TIMESTAMP", XlsxValidationIssueKind.UnexpectedUtcOffset)]
    [InlineData("2500-01-01", "TIMESTAMP_NS", XlsxValidationIssueKind.TemporalOutOfRange)]
    [InlineData("01/02/2024", "DATE", XlsxValidationIssueKind.AmbiguousDate)]
    [InlineData("2024-02-30", "DATE", XlsxValidationIssueKind.InvalidDate)]
    [InlineData("2024-01-01T00:00:00", "TIME", XlsxValidationIssueKind.DateComponentNotAllowed)]
    [InlineData("24:00:00", "TIME", XlsxValidationIssueKind.InvalidTime)]
    [InlineData("12:30:00.1234567", "TIME", XlsxValidationIssueKind.TemporalPrecisionLoss)]
    [InlineData("2024-01-01T00:00:00.0001", "TIMESTAMP_S", XlsxValidationIssueKind.TemporalPrecisionLoss)]
    [InlineData("2024-01-01T00:00:00.0000000001", "TIMESTAMP_NS", XlsxValidationIssueKind.TemporalPrecisionLoss)]
    [InlineData("2024-01-01T12:00:00+15:30", "TIMESTAMPTZ", XlsxValidationIssueKind.InvalidUtcOffset)]
    [InlineData("0001-01-01T00:00:00+01:00", "TIMESTAMPTZ", XlsxValidationIssueKind.TemporalOutOfRange)]
    [InlineData("2262-04-11T23:47:16.854775807", "TIMESTAMP_NS", XlsxValidationIssueKind.TemporalOutOfRange)]
    public void Convert_ShouldRejectTemporalLossOrGuesswork(
        string raw,
        string target,
        XlsxValidationIssueKind expected)
    {
        var converted = XlsxValueConverter.Convert(CreateCell(XlsxCellValueKind.Text, raw), target);

        Assert.Equal(expected, converted.Issue);
        Assert.Null(converted.Value);
    }

    [Fact]
    public void Convert_ShouldPreserveDurationAndAllowLosslessRawTemporalText()
    {
        var duration = new XlsxInterpretedCell(
            1,
            1,
            new XlsxCellValue(XlsxCellValueKind.Number, "1.5"),
            false,
            TemporalValue: XlsxTemporalValueConverter.Convert("1.5", XlsxNumberFormatKind.Duration, false)
        );

        Assert.Equal("129600000000", XlsxValueConverter.Convert(duration, "BIGINT").Value);

        var text = XlsxValueConverter.Convert(duration, "VARCHAR");
        Assert.Equal("1.5", text.Value);
        Assert.True(text.UsesRawFormattedText);

        var invalidDate = new XlsxInterpretedCell(
            1,
            1,
            new XlsxCellValue(XlsxCellValueKind.Number, "60"),
            false,
            TemporalValue: XlsxTemporalValueConverter.Convert("60", XlsxNumberFormatKind.Date, false)
        );

        Assert.Equal(XlsxValidationIssueKind.NonexistentExcelDate, XlsxValueConverter.Convert(invalidDate, "DATE").Issue);

        var rawDate = XlsxValueConverter.Convert(invalidDate, "VARCHAR");
        Assert.Null(rawDate.Issue);
        Assert.Equal("60", rawDate.Value);
        Assert.True(rawDate.UsesRawFormattedText);
    }

    [Fact]
    public void Convert_ShouldDistinguishNullEmptyTextAndActualErrors()
    {
        Assert.Null(XlsxValueConverter.Convert(null, "VARCHAR").Value);
        Assert.Null(XlsxValueConverter.Convert(null, "BIGINT").Issue);

        var empty = CreateCell(XlsxCellValueKind.Text, string.Empty);
        Assert.Equal(string.Empty, XlsxValueConverter.Convert(empty, "VARCHAR").Value);
        Assert.Equal(XlsxValidationIssueKind.TypeMismatch, XlsxValueConverter.Convert(empty, "BIGINT").Issue);

        Assert.Equal(XlsxValidationIssueKind.ExcelError,
            XlsxValueConverter.Convert(CreateCell(XlsxCellValueKind.Error, "#N/A"), "VARCHAR").Issue);
        Assert.Equal(XlsxValidationIssueKind.MissingFormulaResult,
            XlsxValueConverter.Convert(CreateCell(XlsxCellValueKind.MissingFormulaResult, null), "VARCHAR").Issue);
        Assert.Equal(XlsxValidationIssueKind.InvalidText,
            XlsxValueConverter.Convert(CreateCell(XlsxCellValueKind.Text, "bad\0text"), "VARCHAR").Issue);
    }

    [Fact]
    public void Convert_ShouldApplyDateFormatOnlyToTextInMixedColumn()
    {
        var column = new ImportColumnDefinition("Day", "DATE", "dd/MM/yyyy");
        var serial = new XlsxInterpretedCell(
            2, 1, new XlsxCellValue(XlsxCellValueKind.Number, "45293"), false,
            TemporalValue: XlsxTemporalValueConverter.Convert("45293", XlsxNumberFormatKind.Date, false));

        Assert.Equal("2024-01-02", XlsxValueConverter.Convert(
            CreateCell(XlsxCellValueKind.IsoDate, "2024-01-02"), column).Value);
        Assert.Equal("2024-01-02", XlsxValueConverter.Convert(serial, column).Value);
        Assert.Equal("2024-02-01", XlsxValueConverter.Convert(
            CreateCell(XlsxCellValueKind.Text, "1/2/2024"), column).Value);
    }

    [Theory]
    [InlineData("1.2.2024", null, "2024-02-01")]
    [InlineData("1/2/2024", "MM/dd/yyyy", "2024-01-02")]
    [InlineData("1/02/2024", "dd/MM/yyyy", "2024-02-01")]
    [InlineData("01/2/2024", "dd/MM/yyyy", "2024-02-01")]
    public void Convert_ShouldRespectDateOrderWithoutPadding(string value, string? format, string expected)
    {
        var column = new ImportColumnDefinition("Day", "DATE", format);
        Assert.Null(TemporalText.Convert(value, column, out var actual));
        Assert.Equal(expected, actual);
        Assert.Null(TemporalText.Convert(value + " 12:34:56", column with { Type = "TIMESTAMP" }, out var timestamp));
        Assert.Equal(expected + "T12:34:56.000000", timestamp);
    }

    [Fact]
    public void Convert_ShouldRequireExplicitSlashOrderAndRejectInvalidDates()
    {
        var column = new ImportColumnDefinition("Day", "DATE");
        Assert.Equal(TemporalIssue.AmbiguousDate, TemporalText.Convert("1/2/2024", column, out _));
        Assert.Equal(TemporalIssue.InvalidDate, TemporalText.Convert("31.2.2024", column, out _));
    }

    [Theory]
    [InlineData("TIMESTAMP_S", "1969-12-31T23:59:59.000", "1969-12-31T23:59:59.000000")]
    [InlineData("TIMESTAMP_MS", "2024-01-01 01:02:03,12300", "2024-01-01T01:02:03.123000")]
    [InlineData("TIMESTAMP_NS", "1677-09-21T00:12:43.145224194", "-9223372036854775806")]
    [InlineData("TIMESTAMP_NS", "2262-04-11T23:47:16.854775806", "9223372036854775806")]
    [InlineData("TIMESTAMPTZ", "2024-01-01t00:00:00.000001+14:00", "2023-12-31T10:00:00.000001Z")]
    [InlineData("TIME", " 09:00 ", "09:00:00.000000")]
    public void Convert_ShouldPreserveTemporalBoundaries(string type, string value, string expected)
    {
        var column = new ImportColumnDefinition("Value", type);
        Assert.Null(TemporalText.Validate(value, column));
        Assert.Null(TemporalText.Convert(value, column, out var actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("TIME", "24:00:00", "InvalidTime")]
    [InlineData("TIME", "12:00.1", "InvalidTime")]
    [InlineData("TIMESTAMP_S", "2024-01-01T00:00:00.01", "TemporalPrecisionLoss")]
    [InlineData("TIMESTAMP_MS", "2024-01-01T00:00:00.1230001", "TemporalPrecisionLoss")]
    [InlineData("TIMESTAMP_NS", "1677-09-21T00:12:43.145224193", "TemporalOutOfRange")]
    [InlineData("TIMESTAMP_NS", "2262-04-11T23:47:16.854775807", "TemporalOutOfRange")]
    [InlineData("TIMESTAMPTZ", "0001-01-01T00:00:00+00:01", "TemporalOutOfRange")]
    [InlineData("TIMESTAMPTZ", "9999-12-31T23:59:59-00:01", "TemporalOutOfRange")]
    [InlineData("TIMESTAMPTZ", "2024-01-01T00:00:00-00:00", "InvalidUtcOffset")]
    [InlineData("TIMESTAMPTZ", "2024-01-01T00:00:00", "MissingUtcOffset")]
    [InlineData("TIMESTAMP", "2024-01-01T00:00:00Z", "UnexpectedUtcOffset")]
    public void Convert_ShouldReportTheSameIssueAsValidation(string type, string value, string expected)
    {
        var column = new ImportColumnDefinition("Value", type);
        var issue = TemporalText.Validate(value, column);
        Assert.Equal(expected, issue?.ToString());
        Assert.Equal(issue, TemporalText.Convert(value, column, out var actual));
        Assert.Null(actual);
    }

    private static XlsxInterpretedCell CreateCell(XlsxCellValueKind kind, string? value)
    {
        return new XlsxInterpretedCell(1, 1, new XlsxCellValue(kind, value), false);
    }
}
