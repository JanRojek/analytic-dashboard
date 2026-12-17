using System.Text.Json.Serialization;

using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record CsvPreviewConfigurationRequest(
    [property: JsonRequired] char? Delimiter,
    CsvFileEncoding? Encoding,
    bool? HasHeader,
    char? Quote,
    char? Escape,
    bool? ImportAllColumnsAsText,
    int SkipLeadingLines = 0
)
{
    public DelimitedTextImportConfiguration ToConfiguration()
    {
        if (Encoding is null || HasHeader is null
            || ImportAllColumnsAsText is null)
        {
            throw new ArgumentException("Encoding, header and text mode are required.");
        }

        return new DelimitedTextImportConfiguration(
            Delimiter,
            Encoding.Value,
            HasHeader.Value,
            Quote,
            Escape,
            ImportAllColumnsAsText.Value,
            SkipLeadingLines
        );
    }
}
