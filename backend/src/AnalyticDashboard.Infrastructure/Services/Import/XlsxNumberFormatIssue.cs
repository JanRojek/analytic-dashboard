namespace AnalyticDashboard.Infrastructure.Services.Import;

public enum XlsxNumberFormatIssue
{
    None,
    InvalidFormat,
    UnsupportedFormat,
    AmbiguousFormat,
    NoMatchingSection,
    InvalidNumericValue,
    InvalidStyle,
    AmbiguousStyle,
    MissingNumberFormat,
    DuplicateNumberFormat
}
