using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public interface IXlsxImportSessionReader
{
    Task<XlsxImportPreview> ReadPreviewAsync(
        string sourceStorageKey,
        XlsxImportConfiguration configuration,
        CancellationToken cancellationToken);

    Task<XlsxWorkbookMetadata> ReadMetadataAsync(
        string sourceStorageKey,
        CancellationToken cancellationToken);

    Task<XlsxCellRange?> DetectUsedRangeAsync(
        string sourceStorageKey,
        string sheetName,
        CancellationToken cancellationToken);
}
