namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record XlsxInterpretedRow(
    int Row,
    int StartColumn,
    IReadOnlyList<XlsxInterpretedCell?> Cells
);
