using System.Text.Json.Serialization;

using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record XlsxManualCorrectionRequest(
    int? Row,
    int? Column,
    [property: JsonRequired] string? Replacement
)
{
    public XlsxManualCorrection ToCorrection()
    {
        if (Row is null || Column is null)
        {
            throw new ArgumentException("A row and column are required.");
        }

        return new XlsxManualCorrection(Row.Value, Column.Value, Replacement);
    }
}
