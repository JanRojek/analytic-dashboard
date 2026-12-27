using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record XlsxWorksheetPreview(
    XlsxImportConfiguration Configuration,
    bool? SuggestedHasHeader,
    XlsxInterpretedRow? Header,
    IReadOnlyList<XlsxPreviewColumn> Columns,
    IReadOnlyList<XlsxInterpretedRow> Rows
);
