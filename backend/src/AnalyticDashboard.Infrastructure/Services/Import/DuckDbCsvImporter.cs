using System.Globalization;
using System.Text;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

using DuckDB.NET.Data;
using DuckDB.NET.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class DuckDbCsvImporter : IImportExecutor
{
    private static readonly TimeSpan QualityAssessmentTimeout = TimeSpan.FromSeconds(30);

    private readonly IFileStorage _fileStorage;
    private readonly ILogger<DuckDbCsvImporter> _logger;
    private readonly ImportJobOptions _options;
    private readonly TimeProvider _timeProvider;

    public DuckDbCsvImporter(
        IFileStorage fileStorage,
        ILogger<DuckDbCsvImporter> logger,
        IOptions<ImportJobOptions> options,
        TimeProvider timeProvider)
    {
        _fileStorage = fileStorage;
        _logger = logger;
        _options = options.Value;
        _timeProvider = timeProvider;
    }

    public bool SupportsSourceFormat(ImportSourceFormat sourceFormat)
    {
        return sourceFormat.IsDelimitedText();
    }

    async Task<ImportArtifact> IImportExecutor.ImportAsync(
        string sourceStorageKey,
        string resultStorageDirectory,
        IImportPlan? plan,
        CancellationToken cancellationToken)
    {
        if (plan is not null && plan is not DelimitedTextImportPlan)
        {
            throw new ArgumentException(
                "The importer requires a delimited text import plan.",
                nameof(plan)
            );
        }

        try
        {
            return await ImportAsync(
                sourceStorageKey,
                resultStorageDirectory,
                (DelimitedTextImportPlan?)plan,
                cancellationToken
            );
        }
        catch (CsvPreviewException exception) when (exception.Failure == CsvPreviewFailure.RecordTooLarge)
        {
            throw new PermanentImportException(exception.Message, exception, "csv_record_too_large");
        }
        catch (DuckDBException exception)
            when (exception.ErrorType == DuckDBErrorType.InvalidInput)
        {
            throw new PermanentImportException(
                "The delimited text format is invalid.",
                exception,
                exception.ErrorType.ToString()
            );
        }
        catch (DuckDBException exception)
            when (exception.ErrorType == DuckDBErrorType.Conversion)
        {
            throw new PermanentImportException(
                "The source values do not match the detected column types.",
                exception,
                exception.ErrorType.ToString()
            );
        }
        catch (Exception exception)
            when (exception is CsvPreviewException or DecoderFallbackException)
        {
            throw new PermanentImportException(
                "The source does not match the validated import plan.",
                exception
            );
        }
    }

    public Task<ImportArtifact> ImportAsync(
        string sourceStorageKey,
        string resultStorageDirectory,
        CancellationToken cancellationToken)
    {
        return ImportAsync(sourceStorageKey, resultStorageDirectory, null, cancellationToken);
    }

    public async Task<ImportArtifact> ImportAsync(
        string sourceStorageKey,
        string resultStorageDirectory,
        DelimitedTextImportPlan? plan,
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

            var prepared = plan is null
                ? null
                : await PrepareValidatedSourceAsync(
                    tempSourcePath,
                    workspace,
                    plan,
                    cancellationToken
                );

            var result = await ConvertToParquetAsync(
                prepared?.Path ?? tempSourcePath,
                tempParquetPath,
                plan,
                prepared?.Terminator,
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

            var qualityIssueCount = await TryAssessQualityAsync(
                tempParquetPath,
                result.RowCount,
                cancellationToken
            );

            var parquetFileSizeBytes = new FileInfo(tempParquetPath).Length;

            await SaveParquetAsync(
                tempParquetPath,
                resultStorageKey,
                cancellationToken
            );

            return new ImportArtifact(
                resultStorageKey,
                result.RowCount,
                result.ColumnCount,
                qualityIssueCount,
                parquetFileSizeBytes
            );
        }
        finally
        {
            TryDeleteWorkspace(workspace.FullName);
        }
    }

    private static async Task<CsvPreparedSource> PrepareValidatedSourceAsync(
        string sourcePath,
        DirectoryInfo workspace,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken)
    {
        var writePreamble = plan.PreservesLeadingFeff;
        var source = await CsvSourceEncoding.PrepareUtf8Async(
            sourcePath, workspace.FullName, plan.Configuration, cancellationToken, writePreamble);

        CsvPreparedSource prepared;
        try
        {
            prepared = await CsvRepairProcessor.PrepareAsync(
                source, workspace.FullName, plan, cancellationToken, writePreamble: writePreamble);
        }
        catch (CsvStructuralValidationException)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The source no longer matches the validated record structure."
            );
        }

        if (!MatchesValidatedStructure(prepared, plan))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The source no longer matches the validated row count and repair summary."
            );
        }

        if (plan.ValidatedContentSha256 is { } digest
            && !await MatchesValidatedContentAsync(prepared, digest, cancellationToken))
        {
            if (!prepared.NormalizedTerminators || plan.PreservesLeadingFeff)
            {
                throw ContentMismatch();
            }

            // Verify older approvals against the original terminators, then read the normalized equivalent.
            var legacyWorkspace = workspace.CreateSubdirectory("original-terminators");
            var legacy = await CsvRepairProcessor.PrepareAsync(
                source, legacyWorkspace.FullName, plan, cancellationToken,
                normalizeTerminators: false, writePreamble: writePreamble);

            if (!MatchesValidatedStructure(legacy, plan)
                || !await MatchesValidatedContentAsync(legacy, digest, cancellationToken))
            {
                throw ContentMismatch();
            }
        }

        return prepared;
    }

    private static bool MatchesValidatedStructure(CsvPreparedSource prepared, DelimitedTextImportPlan plan) =>
        prepared.ExpectedRowCount == plan.ValidatedRowCount
        && (plan.RepairSummary is null || prepared.RepairSummary == plan.RepairSummary);

    private static async Task<bool> MatchesValidatedContentAsync(
        CsvPreparedSource prepared, string digest, CancellationToken cancellationToken) =>
        string.Equals(await prepared.ComputeContentSha256Async(cancellationToken), digest, StringComparison.Ordinal);

    private static CsvPreviewException ContentMismatch() => new(
        CsvPreviewFailure.InvalidCsv, "The prepared source content no longer matches the validated import plan.");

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
        DelimitedTextImportPlan? plan,
        string? terminator,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection(parquetPath);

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
            ? $"read_csv_auto($sourcePath, header = true, max_line_size = {DuckDbCsvRecordLimit.Bytes})"
            : CsvReadSql.Build(plan, terminator ?? throw new ArgumentNullException(nameof(terminator)));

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

        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (DuckDBException exception) when (DuckDbCsvRecordLimit.IsExceeded(exception))
        {
            throw DuckDbCsvRecordLimit.CreateException();
        }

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

    private async Task<int?> TryAssessQualityAsync(
        string parquetPath,
        int rowCount,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (rowCount == 0)
        {
            return 0;
        }

        using var timeout = new CancellationTokenSource(QualityAssessmentTimeout, _timeProvider);
        using var assessment = CancellationTokenSource.CreateLinkedTokenSource(
            timeout.Token,
            cancellationToken
        );

        try
        {
            var count = await AssessQualityAsync(parquetPath, rowCount, assessment.Token);
            assessment.Token.ThrowIfCancellationRequested();

            return count;
        }
        catch (Exception exception) when (exception is DuckDBException or IOException
            || exception is OperationCanceledException && timeout.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogWarning(
                "Dataset quality assessment did not finish. TimedOut {TimedOut}. ErrorType {ErrorType}.",
                timeout.IsCancellationRequested,
                exception.GetType().Name
            );

            return null;
        }
    }

    private async Task<int> AssessQualityAsync(
        string parquetPath,
        int rowCount,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var connection = CreateConnection(parquetPath);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        using var registration = cancellationToken.Register(
            static state => ((DuckDBCommand)state!).Cancel(),
            command
        );
        cancellationToken.ThrowIfCancellationRequested();

        command.Parameters.Add(new DuckDBParameter("parquetPath", parquetPath));

        // DuckDB writes null counts per column chunk. Missing statistics require reading the data.
        command.CommandText = """
            SELECT CASE WHEN count(*) > 0 AND count(stats_null_count) = count(*)
                THEN count(DISTINCT column_id) FILTER (WHERE stats_null_count > 0)
                END
            FROM parquet_metadata($parquetPath);
            """;

        var count = await command.ExecuteScalarAsync(cancellationToken);
        if (count is long issueCount)
        {
            return checked((int)issueCount);
        }

        cancellationToken.ThrowIfCancellationRequested();
        command.CommandText = """
            SELECT count(COLUMNS(*))
            FROM read_parquet($parquetPath);
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);

        var missingColumns = 0;
        for (var index = 0; index < reader.FieldCount; index++)
        {
            if (reader.GetInt64(index) < rowCount)
            {
                missingColumns++;
            }
        }

        return missingColumns;
    }

    private DuckDBConnection CreateConnection(string parquetPath)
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

        return new DuckDBConnection(connectionString.ConnectionString);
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
