namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public enum XlsxValidationIssueKind
{
    ExcelError,
    MissingFormulaResult,
    InvalidText,
    InvalidNumberFormat,
    TemporalConversion,
    TypeMismatch,
    NumericOutOfRange,
    NumericPrecisionLoss,
    TemporalPrecisionLoss,
    InvalidTemporalValue,
    InvalidDate,
    InvalidTime,
    AmbiguousDate,
    MissingUtcOffset,
    UnexpectedUtcOffset,
    InvalidUtcOffset,
    TimeComponentNotAllowed,
    DateComponentNotAllowed,
    TemporalOutOfRange,
    NonexistentExcelDate,
    TimeOutsideDay,
    DurationOutOfRange
}
