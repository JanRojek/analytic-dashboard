using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record XlsxImportSessionPreviewResponse(
    long Revision,
    XlsxImportConfiguration Configuration,
    bool? SuggestedHasHeader,
    XlsxImportPreviewRow? Header,
    IReadOnlyList<XlsxImportPreviewColumn> Columns,
    IReadOnlyList<XlsxImportPreviewRow> Rows,
    bool HasTruncatedValues,
    bool HasMoreRows
);
