namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record XlsxImportPreviewRow(
    int Row,
    int StartColumn,
    IReadOnlyList<XlsxImportPreviewCell?> Cells
);
