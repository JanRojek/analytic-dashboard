using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record XlsxPreviewConfigurationRequest(
    string? SheetName,
    XlsxCellRangeRequest? Range,
    bool? HasHeader
)
{
    public XlsxImportConfiguration ToConfiguration()
    {
        if (string.IsNullOrWhiteSpace(SheetName)
            || SheetName.Length > 255
            || SheetName.Any(char.IsControl)
            || Range is null
            || HasHeader is null)
        {
            throw new ArgumentException("Worksheet name, range and header selection are required.");
        }

        return new XlsxImportConfiguration(
            SheetName,
            Range.ToRange(),
            HasHeader.Value
        );
    }
}
