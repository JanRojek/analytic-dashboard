using System.Globalization;
using System.Text;
using System.Text.Json;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Storage;

using DuckDB.NET.Data;
using DuckDB.NET.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class DuckDbCsvPreviewReader : ICsvImportPreviewReader
{
    private const int SampleSize = 2048;
    private const int MaxRows = 100;
    private const int MaxColumns = 512;
    private const int MaxCellChars = 512;
    private const int MaxPreviewChars = 1_000_000;

    private static readonly SemaphoreSlim PreviewSlots = new(2, 2);
    private static readonly TimeSpan PreviewTimeout = TimeSpan.FromSeconds(60);

    private readonly LocalFileStorage _fileStorage;
    private readonly ImportJobOptions _options;
    private readonly ILogger<DuckDbCsvPreviewReader> _logger;

    public DuckDbCsvPreviewReader(
        LocalFileStorage fileStorage,
        IOptions<ImportJobOptions> options,
        ILogger<DuckDbCsvPreviewReader> logger)
    {
        _fileStorage = fileStorage;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<CsvImportPreview> ReadAsync(
        string sourceStorageKey,
        CsvImportConfiguration? configuration,
        CancellationToken cancellationToken)
    {
        if (!await PreviewSlots.WaitAsync(0, cancellationToken))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.Busy,
                "All CSV preview slots are busy. Try again shortly."
            );
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PreviewTimeout);

        try
        {
            return await _fileStorage.ExecuteWithReadLeaseAsync(
                sourceStorageKey,
                (path, ct) => Task.Run(() => ReadCoreAsync(path, configuration, ct), ct),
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
                "CSV preview exceeded its execution time limit."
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
            _logger.LogInformation("CSV preview failed. ErrorType {ErrorType}.", exception.ErrorType);

            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "CSV preview failed. Check the encoding, delimiter, header and quoting settings."
            );
        }
        finally
        {
            PreviewSlots.Release();
        }
    }

    private async Task<CsvImportPreview> ReadCoreAsync(
        string sourcePath,
        CsvImportConfiguration? requested,
        CancellationToken cancellationToken)
    {
        var workspace = Directory.CreateTempSubdirectory("aperture-csv-preview-");

        try
        {
            var encoding = requested?.Encoding ?? await CsvSourceEncoding.DetectAsync(
                sourcePath,
                cancellationToken
            );

            var utf8Path = await CsvSourceEncoding.PrepareUtf8Async(
                sourcePath,
                workspace.FullName,
                encoding,
                cancellationToken
            );

            var connectionString = new DuckDBConnectionStringBuilder
            {
                DataSource = DuckDBConnectionStringBuilder.InMemoryDataSource,
                ["threads"] = 1,
                ["memory_limit"] = $"{_options.DuckDbMemoryLimitMb}MiB",
                ["max_temp_directory_size"] = $"{_options.DuckDbMaxTempDirectorySizeMb}MiB",
                ["temp_directory"] = Path.Combine(workspace.FullName, "spill"),
                ["preserve_insertion_order"] = true
            };

            await using var connection = new DuckDBConnection(connectionString.ConnectionString);
            await connection.OpenAsync(cancellationToken);

            var sniffed = await SniffAsync(
                connection,
                utf8Path,
                encoding,
                requested,
                cancellationToken
            );

            return await ReadRowsAsync(
                connection,
                utf8Path,
                sniffed,
                requested is null,
                cancellationToken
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
                    "Could not delete CSV preview workspace. ErrorType {ErrorType}.",
                    exception.GetType().Name
                );
            }
        }
    }

    private static async Task<SniffedCsv> SniffAsync(
        DuckDBConnection connection,
        string sourcePath,
        CsvFileEncoding encoding,
        CsvImportConfiguration? requested,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();

        var dialect = requested is null ? "" : ", " + DialectArguments(requested);

        command.CommandText = $"""
            SELECT Delimiter, Quote, Escape, HasHeader, SkipRows, to_json(Columns)::VARCHAR
            FROM sniff_csv(
                $sourcePath,
                sample_size = {SampleSize},
                skip = 0,
                comment = '',
                strict_mode = true,
                parallel = false
                {dialect}
            );
            """;

        command.Parameters.Add(new DuckDBParameter("sourcePath", sourcePath));

        using var registration = cancellationToken.Register(
            static state => ((DuckDBCommand)state!).Cancel(),
            command
        );

        cancellationToken.ThrowIfCancellationRequested();

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        if (!await reader.ReadAsync(cancellationToken) || Convert.ToInt64(reader.GetValue(4), CultureInfo.InvariantCulture) != 0)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "Could not infer a CSV schema without skipping source rows."
            );
        }

        CsvImportConfiguration configuration;

        try
        {
            configuration = requested ?? new CsvImportConfiguration(
                ParseDetectedCharacter(reader.GetString(0)) ?? throw new ArgumentException(),
                encoding,
                reader.GetBoolean(3),
                ParseDetectedCharacter(reader.GetString(1)),
                ParseDetectedCharacter(reader.GetString(2)),
                false
            );
        }
        catch (ArgumentException)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The detected CSV dialect is unsupported. Select the settings manually."
            );
        }

        var columns = JsonSerializer.Deserialize<SniffedColumn[]>(
            reader.GetString(5),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
        ) ?? [];

        if (columns.Length == 0)
        {
            throw new CsvPreviewException(CsvPreviewFailure.InvalidCsv, "No CSV columns were found.");
        }

        if (columns.Length > MaxColumns)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.TooManyColumns,
                $"CSV preview supports up to {MaxColumns} columns."
            );
        }

        return new SniffedCsv(configuration, columns);
    }

    private static async Task<CsvImportPreview> ReadRowsAsync(
        DuckDBConnection connection,
        string sourcePath,
        SniffedCsv sniffed,
        bool encodingWasInferred,
        CancellationToken cancellationToken)
    {
        var schema = string.Join(", ", sniffed.Columns.Select(
            column => $"{SqlLiteral(column.Name)}: 'VARCHAR'"
        ));

        await using var command = connection.CreateCommand();

        command.CommandText = $$"""
            SELECT *
            FROM read_csv(
                $sourcePath,
                auto_detect = false,
                {{DialectArguments(sniffed.Configuration)}},
                columns = { {{schema}} },
                skip = 0,
                comment = '',
                strict_mode = true,
                ignore_errors = false,
                null_padding = false,
                allow_quoted_nulls = false,
                parallel = false
            )
            LIMIT {{MaxRows}};
            """;

        command.Parameters.Add(new DuckDBParameter("sourcePath", sourcePath));

        using var registration = cancellationToken.Register(
            static state => ((DuckDBCommand)state!).Cancel(),
            command
        );

        cancellationToken.ThrowIfCancellationRequested();

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        if (reader.FieldCount != sniffed.Columns.Length)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The preview schema does not match the detected columns."
            );
        }

        var columns = sniffed.Columns.Select((column, index) => new CsvPreviewColumn(
            reader.GetName(index),
            column.Type,
            sniffed.Configuration.ImportAllColumnsAsText || !CsvImportPlan.IsSupportedType(column.Type)
                ? "VARCHAR"
                : column.Type
        )).ToArray();

        var rows = new List<IReadOnlyList<string?>>();
        var remainingChars = MaxPreviewChars;
        var truncated = false;

        while (await reader.ReadAsync(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var row = new string?[reader.FieldCount];

            for (var index = 0; index < row.Length; index++)
            {
                if (reader.IsDBNull(index))
                {
                    continue;
                }

                var value = reader.GetString(index);
                var length = Math.Min(value.Length, Math.Min(MaxCellChars, remainingChars));

                if (length < value.Length)
                {
                    if (length > 0 && char.IsHighSurrogate(value[length - 1]))
                    {
                        length--;
                    }

                    truncated = true;
                }

                row[index] = value[..length];
                remainingChars -= length;
            }

            rows.Add(row);
        }

        return new CsvImportPreview(
            sniffed.Configuration,
            columns,
            rows,
            truncated,
            encodingWasInferred
        );
    }

    private static string DialectArguments(CsvImportConfiguration configuration)
    {
        return $"delim = {SqlLiteral(configuration.Delimiter.ToString())}, "
            + $"quote = {SqlLiteral(configuration.Quote?.ToString() ?? "")}, "
            + $"escape = {SqlLiteral(configuration.Escape?.ToString() ?? "")}, "
            + $"header = {(configuration.HasHeader ? "true" : "false")}";
    }

    private static string SqlLiteral(string value)
    {
        return "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    private static char? ParseDetectedCharacter(string value)
    {
        return value switch
        {
            "" or "(empty)" => null,
            "\\t" or "(tab)" => '\t',
            { Length: 1 } => value[0],
            _ => throw new ArgumentException("Unsupported detected character.")
        };
    }

    private sealed record SniffedColumn(string Name, string Type);

    private sealed record SniffedCsv(
        CsvImportConfiguration Configuration,
        SniffedColumn[] Columns
    );
}
