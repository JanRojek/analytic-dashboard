using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public interface ICsvImportPreviewReader
{
    Task<CsvImportPreview> ReadAsync(
        string sourceStorageKey,
        CsvImportConfiguration? configuration,
        CancellationToken cancellationToken
    );
}
