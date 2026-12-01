using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ImportSessionPreviewRequest(
    long? ExpectedRevision,
    CsvPreviewConfigurationRequest? Configuration
);

public sealed record CsvPreviewConfigurationRequest(
    char? Delimiter,
    CsvFileEncoding? Encoding,
    bool? HasHeader,
    char? Quote,
    char? Escape,
    bool? ImportAllColumnsAsText
)
{
    public CsvImportConfiguration ToConfiguration()
    {
        if (Delimiter is null || Encoding is null || HasHeader is null
            || ImportAllColumnsAsText is null)
        {
            throw new ArgumentException("Delimiter, encoding, header and text mode are required.");
        }

        return new CsvImportConfiguration(
            Delimiter.Value,
            Encoding.Value,
            HasHeader.Value,
            Quote,
            Escape,
            ImportAllColumnsAsText.Value
        );
    }
}
