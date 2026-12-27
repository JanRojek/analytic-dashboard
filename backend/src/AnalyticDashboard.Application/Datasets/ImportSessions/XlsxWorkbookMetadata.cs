namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record XlsxWorkbookMetadata(
    IReadOnlyList<XlsxWorksheetInfo> Worksheets,
    bool Uses1904DateSystem
);
