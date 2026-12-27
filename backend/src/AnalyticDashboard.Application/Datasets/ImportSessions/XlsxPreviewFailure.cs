namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public enum XlsxPreviewFailure
{
    InvalidWorkbook,
    SourceUnavailable,
    Busy,
    Timeout,
    ResourceLimitExceeded,
    WorksheetNotFound,
    InvalidColumnSchema
}
