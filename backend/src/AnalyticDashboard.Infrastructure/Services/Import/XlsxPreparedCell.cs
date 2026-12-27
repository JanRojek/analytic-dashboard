namespace AnalyticDashboard.Infrastructure.Services.Import;

internal readonly record struct XlsxPreparedCell(
    XlsxInterpretedCell Cell,
    bool IsManualCorrection = false,
    XlsxInterpretedCell? OriginalCell = null
);
