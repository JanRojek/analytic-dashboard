namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record XlsxValidationIssue(
    int Row,
    int Column,
    string ColumnName,
    string TargetType,
    XlsxValidationIssueKind Kind,
    XlsxImportPreviewCell Cell,
    bool IsManualCorrection = false,
    XlsxImportPreviewCell? OriginalCell = null
)
{
    public string? Suggestion => Kind is XlsxValidationIssueKind.NumericPrecisionLoss
        or XlsxValidationIssueKind.NumericOutOfRange
        ? "Choose a compatible type or VARCHAR to keep the original value."
        : null;
}
