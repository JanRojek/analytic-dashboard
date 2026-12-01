using System.Globalization;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.ValueObjects;

using DuckDB.NET.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class DuckDbCsvImporter
{
    private readonly IFileStorage _fileStorage;
    private readonly ILogger<DuckDbCsvImporter> _logger;
    private readonly ImportJobOptions _options;

    public DuckDbCsvImporter(
        IFileStorage fileStorage,
        ILogger<DuckDbCsvImporter> logger,
        IOptions<ImportJobOptions> options)
    {
        _fileStorage = fileStorage;
        _logger = logger;
        _options = options.Value;
    }

    public Task<DuckDbCsvImportResult> ImportAsync(
        string sourceStorageKey,
        string resultStorageDirectory,
        CancellationToken cancellationToken)
    {
        return ImportAsync(sourceStorageKey, resultStorageDirectory, null, cancellationToken);
    }

    public async Task<DuckDbCsvImportResult> ImportAsync(
        string sourceStorageKey,
        string resultStorageDirectory,
        CsvImportPlan? plan,
        CancellationToken cancellationToken)
    {
        var resultStorageKey = $"{resultStorageDirectory}/{Guid.NewGuid():N}.parquet";
        var workspace = Directory.CreateTempSubdirectory("analytic-dashboard-import-");
        var tempSourcePath = Path.Combine(workspace.FullName, "source.csv");
        var tempParquetPath = Path.Combine(workspace.FullName, "data.parquet");

        try
        {
            await CopySourceToTempAsync(
                sourceStorageKey,
                tempSourcePath,
                cancellationToken
            );

            var sourcePath = plan is null
                ? tempSourcePath
                : await CsvSourceEncoding.PrepareUtf8Async(
                    tempSourcePath,
                    workspace.FullName,
                    plan.Configuration,
                    cancellationToken
                );

            if (plan is not null)
            {
                CsvPreparedSource prepared;

                try
                {
                    prepared = await CsvRepairProcessor.PrepareAsync(
                        sourcePath,
                        workspace.FullName,
                        plan,
                        cancellationToken
                    );
                }
                catch (CsvStructuralValidationException)
                {
                    throw new CsvPreviewException(
                        CsvPreviewFailure.InvalidCsv,
                        "The source no longer matches the validated CSV structure."
                    );
                }

                if (prepared.ExpectedRowCount != plan.ValidatedRowCount
                    || (plan.RepairSummary is not null
                        && prepared.RepairSummary != plan.RepairSummary))
                {
                    throw new CsvPreviewException(
                        CsvPreviewFailure.InvalidCsv,
                        "The source no longer matches the validated row count and repair summary."
                    );
                }

                // Older validated plans do not contain a content digest.
                // Keep their existing schema, row count and repair checks.
                if (plan.ValidatedContentSha256 is not null)
                {
                    var contentSha256 = await prepared.ComputeContentSha256Async(
                        cancellationToken
                    );

                    if (!string.Equals(
                        contentSha256,
                        plan.ValidatedContentSha256,
                        StringComparison.Ordinal))
                    {
                        throw new CsvPreviewException(
                            CsvPreviewFailure.InvalidCsv,
                            "The prepared CSV content no longer matches the validated import plan."
                        );
                    }
                }

                sourcePath = prepared.Path;
            }

            var result = await ConvertToParquetAsync(
                sourcePath,
                tempParquetPath,
                plan,
                cancellationToken
            );

            if (plan is not null && (result.RowCount != plan.ValidatedRowCount
                || result.ColumnCount != plan.Columns.Count))
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    "The imported result does not match the validated schema and row count."
                );
            }

            await SaveParquetAsync(
                tempParquetPath,
                resultStorageKey,
                cancellationToken
            );

            return new DuckDbCsvImportResult(
                resultStorageKey,
                result.RowCount,
                result.ColumnCount
            );
        }
        finally
        {
            TryDeleteWorkspace(workspace.FullName);
        }
    }

    private async Task CopySourceToTempAsync(
        string sourceStorageKey,
        string tempSourcePath,
        CancellationToken cancellationToken)
    {
        await using var sourceStream =
            await _fileStorage.OpenReadAsync(
                sourceStorageKey,
                cancellationToken
            );

        await using var tempStream = new FileStream(
            tempSourcePath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.Asynchronous
        );

        await sourceStream.CopyToAsync(
            tempStream,
            cancellationToken
        );
    }

    internal async Task<ImportMetadata> ConvertToParquetAsync(
        string sourcePath,
        string parquetPath,
        CsvImportPlan? plan,
        CancellationToken cancellationToken)
    {
        var connectionString = new DuckDBConnectionStringBuilder
        {
            DataSource = DuckDBConnectionStringBuilder.InMemoryDataSource,
            ["threads"] = _options.DuckDbThreads,
            ["memory_limit"] = $"{_options.DuckDbMemoryLimitMb}MiB",
            ["max_temp_directory_size"] = $"{_options.DuckDbMaxTempDirectorySizeMb}MiB",
            ["temp_directory"] = Path.Combine(Path.GetDirectoryName(parquetPath)!, "spill"),
            ["preserve_insertion_order"] = true
        };
        await using var connection = new DuckDBConnection(connectionString.ConnectionString);

        await connection.OpenAsync(
            cancellationToken
        );

        await using var command =
            connection.CreateCommand();

        using var cancellationRegistration = cancellationToken.Register(
            static state => ((DuckDBCommand)state!).Cancel(),
            command
        );

        cancellationToken.ThrowIfCancellationRequested();

        var csvRead = plan is null
            ? "read_csv_auto($sourcePath, header = true)"
            : CsvReadSql.Build(plan);

        command.CommandText = $"""
            COPY (
                SELECT *
                FROM {csvRead}
            )
            TO $parquetPath
            (
                FORMAT parquet,
                COMPRESSION zstd,
                COMPRESSION_LEVEL 3,
                ROW_GROUP_SIZE 122880
            );
            """;

        command.Parameters.Add(
            new DuckDBParameter(
                "sourcePath",
                sourcePath
            )
        );
        command.Parameters.Add(
            new DuckDBParameter(
                "parquetPath",
                parquetPath
            )
        );

        await command.ExecuteNonQueryAsync(
            cancellationToken
        );

        command.Parameters.Clear();
        command.Parameters.Add(
            new DuckDBParameter(
                "parquetPath",
                parquetPath
            )
        );

        cancellationToken.ThrowIfCancellationRequested();

        command.CommandText = """
            SELECT num_rows
            FROM parquet_file_metadata($parquetPath);
            """;

        var rowCountValue =
            await command.ExecuteScalarAsync(
                cancellationToken
            );

        var rowCount = Convert.ToInt32(
            rowCountValue,
            CultureInfo.InvariantCulture
        );

        command.CommandText = """
            SELECT *
            FROM read_parquet($parquetPath)
            LIMIT 0;
            """;

        int columnCount;

        await using (var reader = await command.ExecuteReaderAsync(
            cancellationToken
        ))
        {
            columnCount = reader.FieldCount;

            if (plan is not null && (columnCount != plan.Columns.Count
                || !Enumerable.Range(0, columnCount).Select(reader.GetName)
                    .SequenceEqual(plan.Columns.Select(column => column.Name))))
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    "The materialized column names do not match the import plan."
                );
            }
        }

        return new ImportMetadata(
            rowCount,
            columnCount
        );
    }

    private async Task SaveParquetAsync(
        string parquetPath,
        string resultStorageKey,
        CancellationToken cancellationToken)
    {
        await using var parquetStream = new FileStream(
            parquetPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.Asynchronous
                | FileOptions.SequentialScan
        );

        await _fileStorage.SaveAsync(
            resultStorageKey,
            parquetStream,
            cancellationToken
        );
    }

    private void TryDeleteWorkspace(
        string directoryPath)
    {
        try
        {
            Directory.Delete(directoryPath, recursive: true);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "Failed to delete temporary DuckDB import workspace {WorkspaceName}. ErrorType {ErrorType}.",
                Path.GetFileName(directoryPath),
                exception.GetType().Name
            );
        }
    }
}
