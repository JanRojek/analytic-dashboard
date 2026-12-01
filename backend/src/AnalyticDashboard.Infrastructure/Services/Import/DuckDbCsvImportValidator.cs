using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Storage;

using DuckDB.NET.Data;
using DuckDB.NET.Native;
using Microsoft.Extensions.Logging;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class DuckDbCsvImportValidator : ICsvImportValidator
{
    private static readonly SemaphoreSlim Slots = new(1, 1);
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    private readonly LocalFileStorage _fileStorage;
    private readonly DuckDbCsvImporter _importer;
    private readonly ILogger<DuckDbCsvImportValidator> _logger;

    public DuckDbCsvImportValidator(
        LocalFileStorage fileStorage,
        DuckDbCsvImporter importer,
        ILogger<DuckDbCsvImportValidator> logger)
    {
        _fileStorage = fileStorage;
        _importer = importer;
        _logger = logger;
    }

    public async Task<int> ValidateAsync(
        string sourceStorageKey,
        CsvImportPlan plan,
        CancellationToken cancellationToken)
    {
        if (!await Slots.WaitAsync(0, cancellationToken))
        {
            throw new CsvPreviewException(CsvPreviewFailure.Busy, "CSV validation is busy.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        try
        {
            return await _fileStorage.ExecuteWithReadLeaseAsync(
                sourceStorageKey,
                (path, ct) => Task.Run(() => ValidateCoreAsync(path, plan, ct), ct),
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
            throw new CsvPreviewException(
                CsvPreviewFailure.Timeout,
                "CSV validation exceeded its execution time limit."
            );
        }
        catch (Exception exception) when (exception is FileNotFoundException
            or DirectoryNotFoundException or StorageNamespaceClosedException)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.SourceUnavailable,
                "The import source is no longer available."
            );
        }
        catch (DecoderFallbackException)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The file cannot be decoded using the selected encoding."
            );
        }
        catch (DuckDBException exception) when (exception.ErrorType is
            DuckDBErrorType.InvalidInput or DuckDBErrorType.Conversion)
        {
            _logger.LogInformation("CSV validation failed. ErrorType {ErrorType}.", exception.ErrorType);

            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "CSV data does not match the selected schema or column types. Try adjusting the settings or importing the affected columns as text."
            );
        }
        finally
        {
            Slots.Release();
        }
    }

    private async Task<int> ValidateCoreAsync(
        string sourcePath,
        CsvImportPlan plan,
        CancellationToken cancellationToken)
    {
        var workspace = Directory.CreateTempSubdirectory("aperture-csv-validation-");

        try
        {
            var utf8Path = await CsvSourceEncoding.PrepareUtf8Async(
                sourcePath,
                workspace.FullName,
                plan.Configuration.Encoding,
                cancellationToken
            );

            var diagnostics = await CsvStructureInspector.InspectAsync(
                utf8Path,
                plan,
                cancellationToken
            );

            if (diagnostics.HasIssues)
            {
                throw new CsvStructuralValidationException(diagnostics);
            }

            var expectedRows = diagnostics.CompletedRecordCount
                - (plan.Configuration.HasHeader ? 1 : 0);

            if (expectedRows > int.MaxValue)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    "The dataset exceeds the supported row count."
                );
            }

            var result = await _importer.ConvertToParquetAsync(
                utf8Path,
                Path.Combine(workspace.FullName, "validation.parquet"),
                plan,
                cancellationToken
            );

            if (result.RowCount != expectedRows || result.ColumnCount != plan.Columns.Count)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    "DuckDB's result does not match the independently inspected CSV structure. No data has been imported."
                );
            }

            return result.RowCount;
        }
        finally
        {
            try
            {
                workspace.Delete(recursive: true);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    "Could not delete CSV validation workspace. ErrorType {ErrorType}.",
                    exception.GetType().Name
                );
            }
        }
    }
}
