using AnalyticDashboard.Application.Datasets.ImportSessions;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record XlsxWorkbookMetadataResponse(
    long Revision,
    IReadOnlyList<XlsxWorksheetInfo> Worksheets,
    bool Uses1904DateSystem,
    string? SuggestedSheetName
);
