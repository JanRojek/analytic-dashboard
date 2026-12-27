using System.Xml;

using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Storage;

using DocumentFormat.OpenXml.Packaging;
using DuckDB.NET.Data;
using DuckDB.NET.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed class DuckDbXlsxImporter : IImportExecutor
{
    private readonly LocalFileStorage _fileStorage;
    private readonly XlsxParquetWriter _writer;
    private readonly ImportJobOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DuckDbXlsxImporter> _logger;

    public DuckDbXlsxImporter(
        LocalFileStorage fileStorage,
        XlsxParquetWriter writer,
        IOptions<ImportJobOptions> options,
        TimeProvider timeProvider,
        ILogger<DuckDbXlsxImporter> logger)
    {
        _fileStorage = fileStorage;
        _writer = writer;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public bool SupportsSourceFormat(ImportSourceFormat sourceFormat)
    {
        return sourceFormat == ImportSourceFormat.Xlsx;
    }

    public async Task<ImportArtifact> ImportAsync(
        string sourceStorageKey,
        string resultStorageDirectory,
        IImportPlan plan,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (plan is not XlsxImportPlan xlsxPlan
            || xlsxPlan.ValidatedRowCount is null
            || xlsxPlan.ValidatedSourceSha256 is null
            || !ImportColumnSchema.HasSupportedTypes(xlsxPlan.Columns))
        {
            throw new PermanentImportException(
                "A validated and supported XLSX import plan is required.",
                new InvalidDataException("Invalid XLSX import plan."),
                "xlsx_invalid_plan"
            );
        }

        var resultStorageKey = $"{resultStorageDirectory}/{Guid.NewGuid():N}.parquet";
        var workspace = Directory.CreateTempSubdirectory("aperture-xlsx-import-");

        try
        {
            var parquetPath = Path.Combine(workspace.FullName, "data.parquet");

            var metadata = await _writer.WriteAsync(
                (snapshotPath, ct) => _fileStorage.ExecuteWithReadLeaseAsync(
                    sourceStorageKey,
                    (path, token) => Task.FromResult(XlsxSourceSnapshot.CopyAndHash(path, snapshotPath, token)),
                    ct
                ),
                parquetPath,
                xlsxPlan,
                cancellationToken
            );

            var qualityIssueCount = await DuckDbParquetQualityAssessor.TryAssessAsync(
                parquetPath,
                metadata.RowCount,
                _options,
                _timeProvider,
                _logger,
                cancellationToken
            );

            var parquetFileSizeBytes = new FileInfo(parquetPath).Length;

            await using var parquetStream = File.OpenRead(parquetPath);
            await _fileStorage.SaveAsync(
                resultStorageKey,
                parquetStream,
                cancellationToken
            );

            return new ImportArtifact(
                resultStorageKey,
                metadata.RowCount,
                metadata.ColumnCount,
                qualityIssueCount,
                parquetFileSizeBytes
            );
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (StorageNamespaceClosedException exception)
        {
            throw new PermanentImportException(
                "The import source is no longer available.",
                exception,
                "xlsx_source_unavailable"
            );
        }
        catch (XlsxPackageLimitException exception)
        {
            throw new PermanentImportException(
                "The XLSX workbook exceeds the supported resource limits.",
                exception,
                "xlsx_resource_limit"
            );
        }
        catch (DuckDBException exception) when (exception.ErrorType is
            DuckDBErrorType.InvalidInput or DuckDBErrorType.Conversion)
        {
            throw new PermanentImportException(
                "The XLSX values could not be written using the validated schema.",
                exception,
                "xlsx_conversion_failed"
            );
        }
        catch (Exception exception) when (exception is InvalidDataException
            or OpenXmlPackageException or FileFormatException or XmlException
            or FormatException or OverflowException)
        {
            throw new PermanentImportException(
                "The XLSX source no longer matches the validated import plan.",
                exception,
                "xlsx_invalid_source"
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
                    "Could not delete XLSX import workspace. ErrorType {ErrorType}.",
                    exception.GetType().Name
                );
            }
        }
    }
}
