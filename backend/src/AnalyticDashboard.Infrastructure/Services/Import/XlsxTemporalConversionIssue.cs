namespace AnalyticDashboard.Infrastructure.Services.Import;

[Flags]
public enum XlsxTemporalConversionIssue
{
    None = 0,
    InvalidNumericValue = 1 << 0,
    UnsupportedNumericRepresentation = 1 << 1,
    InvalidCalendarDate = 1 << 2,
    NonexistentExcelDate = 1 << 3,
    TimeOutsideDay = 1 << 4,
    DurationOutOfRange = 1 << 5,
    PrecisionLoss = 1 << 6,
    InvalidIsoValue = 1 << 7,
    UnsupportedIsoRepresentation = 1 << 8,
    UnsupportedUtcOffset = 1 << 9,
    OffsetNormalizationRequired = 1 << 10
}
