using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public interface ICsvImportPreviewReader
{
    Task<CsvImportPreview> ReadAsync(
        string sourceStorageKey,
        DelimitedTextImportConfiguration? configuration,
        IReadOnlyList<string?>? columnNames,
        CancellationToken cancellationToken
    );

    Task<CsvRawPreview> ReadRawAsync(
        string sourceStorageKey,
        CsvFileEncoding? encoding,
        long offset,
        int skipLeadingLines,
        CancellationToken cancellationToken
    );
}
