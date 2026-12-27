using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class XlsxValueConverter
{
    public static XlsxValueConversionResult Convert(XlsxInterpretedCell? cell, string targetType) =>
        Convert(cell, new ImportColumnDefinition("", targetType));

    public static XlsxValueConversionResult Convert(XlsxInterpretedCell? cell, ImportColumnDefinition column)
    {
        var targetType = column.Type;
        if (cell is null || cell.SourceValue.Kind == XlsxCellValueKind.Blank)
        {
            return new XlsxValueConversionResult(null);
        }

        if (cell.SourceValue.Kind == XlsxCellValueKind.Error)
        {
            return XlsxValueConversionResult.Failure(XlsxValidationIssueKind.ExcelError);
        }

        if (cell.SourceValue.Kind == XlsxCellValueKind.MissingFormulaResult)
        {
            return XlsxValueConversionResult.Failure(XlsxValidationIssueKind.MissingFormulaResult);
        }

        if (cell.SourceValue.HasInvalidText)
        {
            return XlsxValueConversionResult.Failure(XlsxValidationIssueKind.InvalidText);
        }

        var rawValue = cell.SourceValue.Value!;

        // A text column is the lossless escape hatch for temporal values.
        // Keep their source representation, not a rounded or normalized candidate.
        if (targetType == "VARCHAR")
        {
            return new XlsxValueConversionResult(
                rawValue,
                UsesRawFormattedText: cell.TemporalValue is not null
                    || cell.NumberFormat is { Issue: not XlsxNumberFormatIssue.None }
            );
        }

        if (cell.NumberFormat is { Issue: not XlsxNumberFormatIssue.None })
        {
            return XlsxValueConversionResult.Failure(XlsxValidationIssueKind.InvalidNumberFormat);
        }

        if (ImportColumnSchema.IsTemporalType(targetType)
            && cell.SourceValue.Kind is XlsxCellValueKind.Text or XlsxCellValueKind.IsoDate)
        {
            return ConvertTemporal(rawValue, cell.SourceValue.Kind == XlsxCellValueKind.IsoDate
                ? column with { DateFormat = null }
                : column);
        }

        if (cell.TemporalValue is { Issue: not XlsxTemporalConversionIssue.None } invalid)
        {
            return XlsxValueConversionResult.Failure(invalid.Issue switch
            {
                XlsxTemporalConversionIssue.NonexistentExcelDate => XlsxValidationIssueKind.NonexistentExcelDate,
                XlsxTemporalConversionIssue.InvalidCalendarDate => XlsxValidationIssueKind.InvalidDate,
                XlsxTemporalConversionIssue.TimeOutsideDay => XlsxValidationIssueKind.TimeOutsideDay,
                XlsxTemporalConversionIssue.DurationOutOfRange => XlsxValidationIssueKind.DurationOutOfRange,
                XlsxTemporalConversionIssue.PrecisionLoss => XlsxValidationIssueKind.TemporalPrecisionLoss,
                _ => XlsxValidationIssueKind.TemporalConversion
            });
        }

        if (NumericConversion.IsNumeric(targetType))
        {
            string? number = cell.TemporalValue is { Kind: XlsxNumberFormatKind.Duration } duration
                ? duration.CandidateValue
                : cell.TemporalValue is null && cell.SourceValue.Kind is (XlsxCellValueKind.Number or XlsxCellValueKind.Text)
                    ? rawValue
                    : null;

            if (number is null)
            {
                return XlsxValueConversionResult.Failure(XlsxValidationIssueKind.TypeMismatch);
            }

            var issue = cell.SourceValue.Kind == XlsxCellValueKind.Number
                ? NumericConversion.CheckExcelNumber(number, targetType, out var normalized)
                : NumericConversion.Check(number, targetType, out normalized);
            return issue switch
            {
                null => new XlsxValueConversionResult(normalized),
                NumericIssue.NumericOutOfRange => XlsxValueConversionResult.Failure(XlsxValidationIssueKind.NumericOutOfRange),
                NumericIssue.NumericPrecisionLoss => XlsxValueConversionResult.Failure(XlsxValidationIssueKind.NumericPrecisionLoss),
                _ => XlsxValueConversionResult.Failure(XlsxValidationIssueKind.TypeMismatch)
            };
        }

        if (targetType == "BOOLEAN")
        {
            if (cell.TemporalValue is not null)
            {
                return XlsxValueConversionResult.Failure(XlsxValidationIssueKind.TypeMismatch);
            }

            if (cell.SourceValue.Kind is XlsxCellValueKind.Boolean or XlsxCellValueKind.Text or XlsxCellValueKind.Number
                && NumericConversion.TryBoolean(rawValue, out var flag))
            {
                return new XlsxValueConversionResult(flag ? "true" : "false");
            }

            return XlsxValueConversionResult.Failure(XlsxValidationIssueKind.TypeMismatch);
        }

        return cell.TemporalValue is { Kind: not XlsxNumberFormatKind.Duration, CandidateValue: { } candidate }
            && ImportColumnSchema.IsTemporalType(targetType)
            ? ConvertTemporal(candidate, column with { DateFormat = null })
            : XlsxValueConversionResult.Failure(XlsxValidationIssueKind.TypeMismatch);
    }

    private static XlsxValueConversionResult ConvertTemporal(string source, ImportColumnDefinition column)
    {
        var issue = TemporalText.Convert(source, column, out var normalized);
        return issue is null
            ? new XlsxValueConversionResult(normalized)
            : XlsxValueConversionResult.Failure(issue.Value switch
            {
                TemporalIssue.InvalidTemporalValue => XlsxValidationIssueKind.InvalidTemporalValue,
                TemporalIssue.InvalidDate => XlsxValidationIssueKind.InvalidDate,
                TemporalIssue.InvalidTime => XlsxValidationIssueKind.InvalidTime,
                TemporalIssue.AmbiguousDate => XlsxValidationIssueKind.AmbiguousDate,
                TemporalIssue.MissingUtcOffset => XlsxValidationIssueKind.MissingUtcOffset,
                TemporalIssue.UnexpectedUtcOffset => XlsxValidationIssueKind.UnexpectedUtcOffset,
                TemporalIssue.InvalidUtcOffset => XlsxValidationIssueKind.InvalidUtcOffset,
                TemporalIssue.TimeComponentNotAllowed => XlsxValidationIssueKind.TimeComponentNotAllowed,
                TemporalIssue.DateComponentNotAllowed => XlsxValidationIssueKind.DateComponentNotAllowed,
                TemporalIssue.TemporalOutOfRange => XlsxValidationIssueKind.TemporalOutOfRange,
                TemporalIssue.TemporalPrecisionLoss => XlsxValidationIssueKind.TemporalPrecisionLoss,
                _ => XlsxValidationIssueKind.TemporalConversion
            });
    }
}
