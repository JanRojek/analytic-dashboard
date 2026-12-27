namespace AnalyticDashboard.Infrastructure.Services.Import;

internal enum TemporalIssue
{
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
    TemporalPrecisionLoss
}
