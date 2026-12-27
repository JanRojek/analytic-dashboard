namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record XlsxInterpretedCell(
    int Row,
    int Column,
    XlsxCellValue SourceValue,
    bool HasFormula,
    XlsxNumberFormatClassification? NumberFormat = null,
    XlsxTemporalConversionResult? TemporalValue = null
)
{
    public bool HasIssue => SourceValue.HasIssue
        || NumberFormat is { Issue: not XlsxNumberFormatIssue.None }
        || TemporalValue is { Issue: not XlsxTemporalConversionIssue.None };
}
