namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public enum CsvPreviewFailure
{
    InvalidCsv,
    SourceUnavailable,
    Busy,
    Timeout,
    UnsupportedEncoding,
    TooManyColumns,
    RecordTooLarge
}
