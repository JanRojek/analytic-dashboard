using System.Text;
using System.Security.Cryptography;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Storage;

using AnalyticDashboard.Infrastructure.Services.DuckDb;
using DuckDB.NET.Data;
using DuckDB.NET.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class DuckDbCsvImporter : IImportExecutor, IValidatedArtifactExecutor
{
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

    internal async Task VerifyRecordAsync(DelimitedTextImportPlan plan, StructuredEdit edit, string workspace,
        CancellationToken ct)
    {
        // Use the actual CSV reader, including its NULL and quoting rules, before accepting new text.
        var path = Path.Combine(workspace, "edited-record.csv");
        var replacement = plan.ManualCorrections.Single(c => c.RecordNumber == edit.Row).Replacement!;
        var header = CsvReadSql.DiagnosticHeader(plan);
        await File.WriteAllTextAsync(path, header + "\n" + replacement + "\n", new UTF8Encoding(false, true), ct);
        await using var connection = DuckDbImportConnectionFactory.Create(path, _options);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        using var cancellation = ct.Register(command.Cancel);
        command.Parameters.Add(new DuckDBParameter("sourcePath", DuckDbPath.ForFile(path)));
        command.CommandText = $"SELECT * FROM {CsvReadSql.Build(plan, "\n", hasHeader: true)}";
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct) || reader.FieldCount != edit.After.Length)
            throw InvalidRecord();

        for (var i = 0; i < reader.FieldCount; i++)
        {
            var value = reader.IsDBNull(i) ? null : reader.GetString(i);
            if (value != edit.After[i])
                throw InvalidRecord();
        }
        if (await reader.ReadAsync(ct))
            throw InvalidRecord();

        static CsvPreviewException InvalidRecord() => new(CsvPreviewFailure.InvalidCsv,
            "The edited record does not round-trip in the selected dialect.");
    }

    internal Task DiagnoseAsync(string source, string workspace, DelimitedTextImportPlan plan,
        ImportDiagnosticIndex index, CancellationToken ct, ImportAnalysisContext? analysis) =>
        DelimitedDiagnosticScan.RunAsync(source, workspace, plan, _options, index, ct, analysis);

    public bool SupportsSourceFormat(ImportSourceFormat sourceFormat)
    {
        return sourceFormat.IsDelimitedText();
    }

    async Task<ImportArtifact> IImportExecutor.ImportAsync(
        string sourceStorageKey,
        string resultStorageDirectory,
        IImportPlan plan,
        CancellationToken cancellationToken)
    {
        if (plan is not DelimitedTextImportPlan csvPlan)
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
                csvPlan,
                cancellationToken
            );
        }
        catch (DelimitedValueValidationException exception)
        {
            throw new PermanentImportException(exception.Message, exception, "csv_invalid_numeric_value");
        }
        catch (InvalidDataException exception)
        {
            throw new PermanentImportException(
                "The Parquet result does not match the import schema.",
                exception,
                "csv_invalid_schema"
            );
        }
        catch (CsvPreviewException exception) when (exception.Failure == CsvPreviewFailure.ResourceLimitExceeded)
        {
            throw new PermanentImportException(exception.Message, exception, "csv_resource_limit");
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

    public async Task<ImportArtifact> ImportAsync(
        string sourceStorageKey,
        string resultStorageDirectory,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken)
    {
        if (plan?.ValidatedRowCount is null || !ImportColumnSchema.HasSupportedTypes(plan.Columns))
        {
            throw new PermanentImportException(
                "A validated import plan with supported column types is required.",
                new InvalidDataException("Invalid delimited text import plan."),
                "csv_invalid_plan"
            );
        }

        var resultStorageKey = $"{resultStorageDirectory}/{Guid.NewGuid():N}.parquet";
        using var lease = _fileStorage is LocalFileStorage local
            ? await local.CreateWorkspaceAsync(cancellationToken)
            : null;
        var workspace = lease?.Directory ?? Directory.CreateTempSubdirectory("analytic-dashboard-import-");
        var tempSourcePath = Path.Combine(workspace.FullName, "source.csv");
        var tempParquetPath = Path.Combine(workspace.FullName, "data.parquet");

        try
        {
            await CopySourceToTempAsync(
                sourceStorageKey,
                tempSourcePath,
                cancellationToken
            );

            var prepared = await PrepareValidatedSourceAsync(
                tempSourcePath,
                workspace,
                plan,
                cancellationToken
            );

            var result = await ConvertToParquetAsync(
                prepared.Path,
                tempParquetPath,
                plan,
                prepared.Terminator,
                prepared.ExpectedRowCount,
                cancellationToken
            );

            var qualityIssueCount = await DuckDbParquetQualityAssessor.TryAssessAsync(
                tempParquetPath,
                result.RowCount,
                _options,
                _timeProvider,
                _logger,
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
            if (lease is null)
            {
                TryDeleteWorkspace(workspace.FullName);
            }
        }
    }

    async Task<ImportArtifact> IValidatedArtifactExecutor.VerifyValidatedArtifactAsync(
        ValidatedImportArtifact artifact,
        IImportPlan importPlan,
        CancellationToken cancellationToken)
    {
        if (importPlan is not DelimitedTextImportPlan plan)
        {
            throw new InvalidDataException("A delimited text plan is required for this artifact.");
        }

        if (_fileStorage is not LocalFileStorage storage)
        {
            throw new InvalidOperationException("Validated artifacts require local storage leases.");
        }

        using var lease = await storage.CreateWorkspaceAsync(cancellationToken);
        var workspace = lease.Directory;
        try
        {
            return await storage.ExecuteWithReadLeaseAsync(artifact.SourceStorageKey, artifact.StorageKey,
                async (sourcePath, parquetPath, token) =>
                {
                    await PrepareValidatedSourceAsync(sourcePath, workspace, plan, token);
                    await using var file = File.OpenRead(parquetPath);
                    if (file.Length != artifact.SizeBytes)
                    {
                        throw new InvalidDataException("Unexpected validated Parquet file size.");
                    }

                    var digest = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
                    if (digest != artifact.ParquetSha256)
                    {
                        throw new InvalidDataException("Validated Parquet digest mismatch.");
                    }

                    var metadata = await VerifySchemaAsync(parquetPath, workspace, plan, token);
                    var quality = await DuckDbParquetQualityAssessor.TryAssessAsync(
                        parquetPath, metadata.RowCount, _options, _timeProvider, _logger, token, workspace.FullName);
                    return new ImportArtifact(artifact.StorageKey, metadata.RowCount, metadata.ColumnCount,
                        quality, file.Length, digest);
                }, cancellationToken);
        }
        catch (CsvPreviewException exception) when (exception.Failure == CsvPreviewFailure.ResourceLimitExceeded)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new PermanentImportException(exception.Message, exception, "csv_resource_limit");
        }
        catch (Exception exception) when (exception is CsvPreviewException or DecoderFallbackException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new PermanentImportException("The source does not match the validated import plan.",
                exception, "csv_source_integrity");
        }
        catch (Exception exception) when (exception is InvalidDataException or FileNotFoundException or DirectoryNotFoundException
            or StorageNamespaceClosedException or OverflowException
            || exception is DuckDBException { ErrorType: DuckDBErrorType.InvalidInput or DuckDBErrorType.Conversion })
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new PermanentImportException("The validated import artifact or source failed integrity checks.",
                exception, "csv_artifact_integrity");
        }
    }

    private async Task<ImportMetadata> VerifySchemaAsync(
        string parquetPath,
        DirectoryInfo workspace,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken)
    {
        await using var connection = DuckDbImportConnectionFactory.Create(
            Path.Combine(workspace.FullName, "data.parquet"), _options);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Parameters.Add(new DuckDBParameter("parquetPath", DuckDbPath.ForFile(parquetPath)));
        using var registration = cancellationToken.Register(
            static state => ((DuckDBCommand)state!).Cancel(), command);
        return await ParquetSchemaValidator.ValidateAsync(
            command, plan.Columns, plan.ValidatedRowCount!.Value, cancellationToken);
    }

    private static async Task<CsvPreparedSource> PrepareValidatedSourceAsync(
        string sourcePath,
        DirectoryInfo workspace,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken)
    {
        await CsvSourceEncoding.VerifyCorrectionSourceAsync(sourcePath, plan, cancellationToken);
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
        DelimitedTextImportPlan plan,
        string? terminator,
        long expectedRowCount,
        CancellationToken cancellationToken,
        bool preparedRecords = false)
    {
        await using var connection = DuckDbImportConnectionFactory.Create(parquetPath, _options);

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

        var csvRead = CsvReadSql.Build(plan, terminator ?? throw new ArgumentNullException(nameof(terminator)));

        command.Parameters.Add(new DuckDBParameter("sourcePath", DuckDbPath.ForFile(sourcePath)));

        var projection = await DelimitedValueValidator.CheckAsync(
            command, csvRead, plan, cancellationToken, preparedRecords);

        command.CommandText = $"""
            COPY (
                SELECT {projection}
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

        command.Parameters.Add(new DuckDBParameter("parquetPath", DuckDbPath.ForFile(parquetPath)));

        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (DuckDBException exception) when (DuckDbCsvRecordLimit.IsExceeded(exception))
        {
            throw DuckDbCsvRecordLimit.CreateException();
        }

        command.Parameters.Clear();
        command.Parameters.Add(new DuckDBParameter("parquetPath", DuckDbPath.ForFile(parquetPath)));

        return await ParquetSchemaValidator.ValidateAsync(
            command, plan.Columns, expectedRowCount, cancellationToken);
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
