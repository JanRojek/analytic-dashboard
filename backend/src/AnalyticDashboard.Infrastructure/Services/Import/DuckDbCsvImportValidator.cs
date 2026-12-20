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

    public async Task<CsvValidationSummary> ValidateAsync(
        string sourceStorageKey,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken)
    {
        if (!await Slots.WaitAsync(0, cancellationToken))
        {
            throw new CsvPreviewException(CsvPreviewFailure.Busy, "Import validation is busy.");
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
                "Import validation exceeded its execution time limit."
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
        finally
        {
            Slots.Release();
        }
    }

    private async Task<CsvValidationSummary> ValidateCoreAsync(
        string sourcePath,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken)
    {
        var workspace = Directory.CreateTempSubdirectory("aperture-csv-validation-");

        try
        {
            var utf8Path = await CsvSourceEncoding.PrepareUtf8Async(
                sourcePath,
                workspace.FullName,
                plan.Configuration,
                cancellationToken
            );

            var prepared = await CsvRepairProcessor.PrepareAsync(
                utf8Path,
                workspace.FullName,
                plan,
                cancellationToken
            );

            var contentSha256 = await prepared.ComputeContentSha256Async(
                cancellationToken
            );

            ImportMetadata result;

            try
            {
                result = await _importer.ConvertToParquetAsync(
                    prepared.Path,
                    Path.Combine(workspace.FullName, "validation.parquet"),
                    plan,
                    prepared.Terminator,
                    cancellationToken
                );
            }
            catch (DuckDBException exception) when (exception.ErrorType is
                DuckDBErrorType.InvalidInput or DuckDBErrorType.Conversion)
            {
                _logger.LogInformation(
                    "CSV validation failed. ErrorType {ErrorType}.",
                    exception.ErrorType
                );

                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    "The data does not match the selected schema or column types. Try adjusting the settings or importing the affected columns as text.",
                    prepared.Diagnostics
                );
            }

            if (result.RowCount != prepared.ExpectedRowCount || result.ColumnCount != plan.Columns.Count)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    "DuckDB's result does not match the independently inspected record structure. No data has been imported."
                );
            }

            return new CsvValidationSummary(
                result.RowCount,
                prepared.RepairSummary,
                prepared.Diagnostics,
                contentSha256
            );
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
