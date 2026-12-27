using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record XlsxWorksheetRangeResponse(
    long Revision,
    string SheetName,
    XlsxCellRange? UsedRange,
    bool CanImportDetectedRange
);
