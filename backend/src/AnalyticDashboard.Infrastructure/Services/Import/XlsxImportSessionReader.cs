using System.Xml;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Storage;

using DocumentFormat.OpenXml.Packaging;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class XlsxImportSessionReader : IXlsxImportSessionReader, IXlsxImportValidator
{
    private static readonly SemaphoreSlim PreviewSlots = new(2, 2);
    private static readonly TimeSpan PreviewTimeout = TimeSpan.FromSeconds(60);

    private static readonly SemaphoreSlim ValidationSlots = new(1, 1);
    private static readonly TimeSpan ValidationTimeout = TimeSpan.FromMinutes(5);

    private readonly LocalFileStorage _fileStorage;
    private readonly XlsxWorkbookReader _workbookReader;
    private readonly XlsxWorksheetPreviewReader _previewReader;
    private readonly XlsxWorkbookValidator _validator;

    public XlsxImportSessionReader(
        LocalFileStorage fileStorage,
        XlsxWorkbookReader workbookReader,
        XlsxWorksheetPreviewReader previewReader,
        XlsxWorkbookValidator validator)
    {
        _fileStorage = fileStorage;
        _workbookReader = workbookReader;
        _previewReader = previewReader;
        _validator = validator;
    }

    public Task<XlsxImportPreview> ReadPreviewAsync(
        string sourceStorageKey,
        XlsxImportConfiguration configuration,
        CancellationToken cancellationToken)
    {
        return ExecuteReadAsync(
            sourceStorageKey,
            (path, ct) =>
            {
                _workbookReader.Resources.CheckRange(configuration);
                EnsureWorksheetExists(path, configuration.SheetName, ct);

                var preview = _previewReader.Read(
                    path,
                    configuration,
                    XlsxWorksheetPreviewReader.MaxPreviewRows,
                    ct
                );

                return XlsxImportPreviewProjection.Create(preview, ct);
            },
            cancellationToken
        );
    }

    public Task<XlsxWorkbookMetadata> ReadMetadataAsync(
        string sourceStorageKey,
        CancellationToken cancellationToken)
    {
        return ExecuteReadAsync(
            sourceStorageKey,
            _workbookReader.ReadMetadata,
            cancellationToken
        );
    }

    public Task<XlsxCellRange?> DetectUsedRangeAsync(
        string sourceStorageKey,
        string sheetName,
        CancellationToken cancellationToken)
    {
        return ExecuteReadAsync(
            sourceStorageKey,
            (path, ct) =>
            {
                EnsureWorksheetExists(path, sheetName, ct);

                return _workbookReader.DetectUsedRange(path, sheetName, ct);
            },
            cancellationToken
        );
    }

    public Task<XlsxValidationSummary> ValidateAsync(
        string sourceStorageKey,
        XlsxImportPlan plan,
        CancellationToken cancellationToken)
    {
        return ExecuteReadAsync(
            sourceStorageKey,
            (path, ct) => _validator.Validate(path, plan, ct),
            cancellationToken,
            ValidationSlots,
            ValidationTimeout,
            "validation"
        );
    }

    private void EnsureWorksheetExists(string path, string sheetName, CancellationToken cancellationToken)
    {
        var metadata = _workbookReader.ReadMetadata(path, cancellationToken);

        if (!metadata.Worksheets.Any(sheet => string.Equals(sheet.Name, sheetName, StringComparison.Ordinal)))
        {
            throw new XlsxPreviewException(
                XlsxPreviewFailure.WorksheetNotFound,
                "The selected worksheet was not found."
            );
        }
    }

    private async Task<T> ExecuteReadAsync<T>(
        string sourceStorageKey,
        Func<string, CancellationToken, T> operation,
        CancellationToken cancellationToken,
        SemaphoreSlim? slots = null,
        TimeSpan? timeLimit = null,
        string operationName = "preview")
    {
        slots ??= PreviewSlots;

        if (!await slots.WaitAsync(0, cancellationToken))
        {
            throw new XlsxPreviewException(
                XlsxPreviewFailure.Busy,
                $"All XLSX {operationName} slots are busy. Try again shortly."
            );
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(timeLimit ?? PreviewTimeout);

        try
        {
            return await _fileStorage.ExecuteWithReadLeaseAsync(
                sourceStorageKey,
                (path, ct) => Task.Run(() =>
                {
                    var value = operation(path, ct);
                    ct.ThrowIfCancellationRequested();
                    return value;
                }, ct),
                timeout.Token
            );
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception) when (timeout.IsCancellationRequested)
        {
            throw new XlsxPreviewException(
                XlsxPreviewFailure.Timeout,
                $"XLSX {operationName} exceeded its execution time limit."
            );
        }
        catch (StorageLeaseTimeoutException exception)
        {
            throw new XlsxPreviewException(XlsxPreviewFailure.Timeout, exception.Message);
        }
        catch (Exception exception) when (exception is FileNotFoundException
            or DirectoryNotFoundException or StorageNamespaceClosedException)
        {
            throw new XlsxPreviewException(
                XlsxPreviewFailure.SourceUnavailable,
                "The import source is no longer available."
            );
        }
        catch (ImportResourceLimitException exception)
        {
            throw new XlsxPreviewException(XlsxPreviewFailure.ResourceLimitExceeded, exception.Message);
        }
        catch (Exception exception) when (exception is InvalidDataException
            or OpenXmlPackageException or XmlException or FormatException or OverflowException
            || exception is FileFormatException)
        {
            throw new XlsxPreviewException(
                XlsxPreviewFailure.InvalidWorkbook,
                "The file is not a valid or supported XLSX workbook."
            );
        }
        finally
        {
            slots.Release();
        }
    }
}
