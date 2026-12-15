using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record CsvPreviewConfigurationRequest(
    char? Delimiter,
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
        if (Delimiter is null || Encoding is null || HasHeader is null
            || ImportAllColumnsAsText is null)
        {
            throw new ArgumentException("Delimiter, encoding, header and text mode are required.");
        }

        return new DelimitedTextImportConfiguration(
            Delimiter.Value,
            Encoding.Value,
            HasHeader.Value,
            Quote,
            Escape,
            ImportAllColumnsAsText.Value,
            SkipLeadingLines
        );
    }
}
