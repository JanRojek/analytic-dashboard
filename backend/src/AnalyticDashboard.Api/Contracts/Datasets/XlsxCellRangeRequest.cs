using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record XlsxCellRangeRequest(
    int? StartRow,
    int? EndRow,
    int? StartColumn,
    int? EndColumn
)
{
    public XlsxCellRange ToRange()
    {
        if (StartRow is null || EndRow is null || StartColumn is null || EndColumn is null)
        {
            throw new ArgumentException("All four range boundaries are required.");
        }

        return new XlsxCellRange(
            StartRow.Value,
            EndRow.Value,
            StartColumn.Value,
            EndColumn.Value
        );
    }
}
