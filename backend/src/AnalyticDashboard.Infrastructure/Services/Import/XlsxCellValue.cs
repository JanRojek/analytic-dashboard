using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record XlsxCellValue(
    XlsxCellValueKind Kind,
    string? Value
)
{
    public bool HasIssue => Kind is XlsxCellValueKind.Error or XlsxCellValueKind.MissingFormulaResult
        || HasInvalidText;

    public bool HasInvalidText => Kind == XlsxCellValueKind.Text && Value is not null
        && XlsxTextValue.HasInvalidText(Value);
}
