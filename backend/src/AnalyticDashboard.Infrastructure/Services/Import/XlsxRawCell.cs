using DocumentFormat.OpenXml.Spreadsheet;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record XlsxRawCell(
    int Row,
    int Column,
    Cell Cell
)
{
    public uint? RowStyleIndex { get; init; }

    public uint? ColumnStyleIndex { get; init; }

    public XlsxNumberFormatIssue ImplicitStyleIssue { get; init; }
}
