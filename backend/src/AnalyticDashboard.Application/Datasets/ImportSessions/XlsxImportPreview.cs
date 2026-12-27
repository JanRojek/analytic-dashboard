using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record XlsxImportPreview(
    XlsxImportConfiguration Configuration,
    bool? SuggestedHasHeader,
    XlsxImportPreviewRow? Header,
    IReadOnlyList<XlsxImportPreviewColumn> Columns,
    IReadOnlyList<XlsxImportPreviewRow> Rows,
    bool HasTruncatedValues,
    bool HasMoreRows
);
