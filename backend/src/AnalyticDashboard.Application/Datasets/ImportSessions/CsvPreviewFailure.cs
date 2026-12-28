namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public enum CsvPreviewFailure
{
    InvalidCsv,
    AmbiguousEncoding,
    AmbiguousDialect,
    SourceUnavailable,
    Busy,
    Timeout,
    UnsupportedEncoding,
    TooManyColumns,
    RecordTooLarge,
    ResourceLimitExceeded
}
