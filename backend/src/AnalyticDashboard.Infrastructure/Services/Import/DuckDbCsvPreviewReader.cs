using System.Globalization;
using System.Text;
using System.Text.Json;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Storage;

using AnalyticDashboard.Infrastructure.Services.DuckDb;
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
    private const int MaxRawPreviewChars = 32_768;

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

    public Task<CsvImportPreview> ReadAsync(
        string sourceStorageKey,
        DelimitedTextImportConfiguration? configuration,
        IReadOnlyList<string?>? columnNames,
        CancellationToken cancellationToken,
        CsvFileEncoding? encoding = null)
    {
        return ExecutePreviewAsync(
            sourceStorageKey,
            (path, workspace, ct) => ReadCoreAsync(path, workspace!, configuration, columnNames, encoding, ct),
            needsWorkspace: true,
            cancellationToken
        );
    }

    public Task<CsvRawPreview> ReadRawAsync(
        string sourceStorageKey,
        CsvFileEncoding? encoding,
        long offset,
        int skipLeadingLines,
        CancellationToken cancellationToken)
    {
        return ExecutePreviewAsync(
            sourceStorageKey,
            (path, _, ct) => ReadRawCoreAsync(path, encoding, offset, skipLeadingLines, ct),
            needsWorkspace: false,
            cancellationToken
        );
    }

    private async Task<T> ExecutePreviewAsync<T>(
        string sourceStorageKey,
        Func<string, DirectoryInfo?, CancellationToken, Task<T>> operation,
        bool needsWorkspace,
        CancellationToken cancellationToken)
    {
        if (!await PreviewSlots.WaitAsync(0, cancellationToken))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.Busy,
                "All import preview slots are busy. Try again shortly."
            );
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PreviewTimeout);

        try
        {
            using var workspace = needsWorkspace ? await _fileStorage.CreateWorkspaceAsync(timeout.Token) : null;
            return await _fileStorage.ExecuteWithReadLeaseAsync(
                sourceStorageKey,
                (path, ct) => Task.Run(() => operation(path, workspace?.Directory, ct), ct),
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
                "Import preview exceeded its execution time limit."
            );
        }
        catch (StorageLeaseTimeoutException exception)
        {
            throw new CsvPreviewException(CsvPreviewFailure.Busy, exception.Message);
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
        catch (DuckDBException exception) when (DuckDbCsvRecordLimit.IsExceeded(exception))
        {
            throw DuckDbCsvRecordLimit.CreateException();
        }
        catch (DuckDBException exception) when (exception.ErrorType is
            DuckDBErrorType.InvalidInput or DuckDBErrorType.Conversion)
        {
            _logger.LogInformation("Delimited text preview failed. ErrorType {ErrorType}.", exception.ErrorType);

            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "Import preview failed. Check the encoding, delimiter, header and quoting settings."
            );
        }
        finally
        {
            PreviewSlots.Release();
        }
    }

    private static async Task<CsvRawPreview> ReadRawCoreAsync(
        string sourcePath,
        CsvFileEncoding? requested,
        long offset,
        int skipLeadingLines,
        CancellationToken cancellationToken)
    {
        var encoding = requested is null or CsvFileEncoding.Utf8
            ? (await CsvSourceEncoding.DetectAsync(
                sourcePath, cancellationToken, requireUtf8: requested is not null)).Encoding
            : requested.Value;

        using var reader = await CsvSourceEncoding.OpenReaderAsync(
            sourcePath,
            encoding,
            cancellationToken
        );

        if (offset < 0 || skipLeadingLines is < 0 or > DelimitedTextImportConfiguration.MaxSkipLeadingLines)
        {
            throw new CsvPreviewException(CsvPreviewFailure.InvalidCsv, "Invalid raw preview range.");
        }

        var linesRemaining = skipLeadingLines;
        var scanned = 0L;

        while (linesRemaining > 0)
        {
            if (scanned++ % (64 * 1024) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var character = reader.Read();

            if (character < 0)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    "No content remains after skipping the selected leading lines."
                );
            }

            if (character == '\r' && reader.Peek() == '\n')
            {
                reader.Read();
            }

            if (character is '\r' or '\n')
            {
                linesRemaining--;
            }
        }

        if (skipLeadingLines > 0 && reader.Peek() < 0)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "No content remains after skipping the selected leading lines."
            );
        }

        var buffer = new char[MaxRawPreviewChars + 1];
        var remaining = offset;

        while (remaining > 0)
        {
            var toRead = (int)Math.Min(remaining, buffer.Length);
            var skipped = await reader.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken);

            if (skipped == 0)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    "The raw preview offset is beyond the end of the source."
                );
            }

            remaining -= skipped;
        }

        var count = await reader.ReadBlockAsync(buffer.AsMemory(), cancellationToken);

        if (count > 0 && char.IsLowSurrogate(buffer[0]))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The raw preview offset splits a Unicode character."
            );
        }

        var truncated = count > MaxRawPreviewChars;
        var length = Math.Min(count, MaxRawPreviewChars);

        if (truncated && char.IsHighSurrogate(buffer[length - 1]))
        {
            length--;
        }

        return new CsvRawPreview(
            encoding,
            new string(buffer, 0, length),
            truncated,
            requested is null,
            offset,
            skipLeadingLines
        );
    }

    private async Task<CsvImportPreview> ReadCoreAsync(
        string sourcePath,
        DirectoryInfo workspace,
        DelimitedTextImportConfiguration? requested,
        IReadOnlyList<string?>? columnNames,
        CsvFileEncoding? selectedEncoding,
        CancellationToken cancellationToken)
    {
        var explicitEncoding = requested?.Encoding ?? selectedEncoding;
        var (encoding, hasQuotes) = explicitEncoding is null or CsvFileEncoding.Utf8
            ? await CsvSourceEncoding.DetectAsync(sourcePath, cancellationToken, requireUtf8: explicitEncoding is not null)
            : (explicitEncoding.Value, true);

        var preparation = requested ?? new DelimitedTextImportConfiguration(
            ',',
            encoding,
            true,
            '"',
            '"',
            false
        );

        var source = await CsvSourceEncoding.PrepareUtf8Async(
            sourcePath,
            workspace.FullName,
            preparation,
            cancellationToken
        );

        var connectionString = new DuckDBConnectionStringBuilder
        {
            DataSource = DuckDBConnectionStringBuilder.InMemoryDataSource,
            ["threads"] = 1,
            ["memory_limit"] = $"{_options.DuckDbMemoryLimitMb}MiB",
            ["max_temp_directory_size"] = $"{_options.DuckDbMaxTempDirectorySizeMb}MiB",
            ["temp_directory"] = DuckDbPath.ForSpillDirectory(Path.Combine(workspace.FullName, "spill")),
            ["preserve_insertion_order"] = true
        };

        await using var connection = new DuckDBConnection(connectionString.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        var manual = columnNames is null ? null : new SniffedCsv(
            requested ?? throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv, "A manual schema requires a complete delimited text configuration."),
            NormalizeManualColumns(columnNames)
        );

        try
        {
            if (requested?.HasHeader != false
                && await CsvPreviewNormalizer.StartsWithBlankRecordAsync(source.Path, cancellationToken))
            {
                throw new CsvPreviewException(CsvPreviewFailure.InvalidCsv, CsvStructuralIssue.BlankHeaderMessage);
            }

            var preview = await ReadPreviewAsync(
                connection, source.Path, workspace.FullName, encoding, requested, manual, hasQuotes, cancellationToken);
            return preview with { EncodingWasInferred = explicitEncoding is null };
        }
        catch (Exception exception) when (manual is not null && (
            IsPreviewDataError(exception) || exception is DuckDBException { ErrorType: DuckDBErrorType.Conversion }))
        {
            cancellationToken.ThrowIfCancellationRequested();

            return new CsvImportPreview(
                manual.Configuration,
                manual.Columns.Select(column => new CsvPreviewColumn(column.Name, "VARCHAR", "VARCHAR")).ToArray(),
                [],
                false,
                false,
                IsSchemaOnly: true
            );
        }
    }

    private static async Task<CsvImportPreview> ReadPreviewAsync(
        DuckDBConnection connection,
        string path,
        string workspace,
        CsvFileEncoding encoding,
        DelimitedTextImportConfiguration? requested,
        SniffedCsv? manual,
        bool hasQuotes,
        CancellationToken cancellationToken)
    {
        if (requested is null)
        {
            var alternatives = new List<(DelimitedTextImportConfiguration Configuration, string? Record)>();
            var inferred = await CsvPreviewNormalizer.InferAsync(
                path, workspace, encoding, MaxRows + 1, hasQuotes, alternatives, cancellationToken);
            if (inferred is null)
            {
                if (alternatives.Count > 0)
                {
                    var choices = await ReadAlternativesAsync(
                        connection, path, workspace, alternatives, cancellationToken);
                    if (choices.Count > 1)
                    {
                        throw new CsvPreviewException(
                            CsvPreviewFailure.AmbiguousDialect,
                            "More than one interpretation is possible. Choose a dialect or edit the settings.",
                            alternatives: choices);
                    }
                }

                // Inference can stop before the first complete wide record. Let DuckDB
                // diagnose its own byte limit without using its guess as the selected dialect.
                try
                {
                    await SniffAsync(connection, path, encoding, null, cancellationToken);
                }
                catch (Exception exception) when (IsPreviewDataError(exception))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv, "Could not safely infer a delimited text dialect. Select the delimiter and quoting settings manually.");
            }

            var candidate = inferred.Value;
            var sniffed = await SniffAsync(
                connection, candidate.Path, encoding, candidate.Configuration, cancellationToken,
                terminator: candidate.Terminator, inferHeader: true);
            if (sniffed.Columns.Length != candidate.Fields
                || sniffed.Configuration.Delimiter != candidate.Configuration.Delimiter
                || sniffed.Configuration.Quote != candidate.Configuration.Quote
                || sniffed.Configuration.Escape != candidate.Configuration.Escape)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv, "The preview does not match the inferred dialect.");
            }

            var preview = await ReadRowsAsync(
                connection, candidate.Path, sniffed, true, candidate.Terminator, cancellationToken);
            return CheckRecordCount(preview, candidate.Records, sniffed.Configuration.HasHeader);
        }

        var terminator = await CsvPreviewNormalizer.InspectTerminatorAsync(
            path, requested, MaxRows + (requested.HasHeader ? 1 : 0), cancellationToken);
        if (terminator is not (null or "\r\n"))
        {
            try
            {
                var sniffed = manual ?? await SniffAsync(
                    connection, path, encoding, requested, cancellationToken, terminator: terminator);
                return await ReadRowsAsync(connection, path, sniffed, false, terminator, cancellationToken);
            }
            catch (Exception exception) when (IsPreviewDataError(exception))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await CsvPreviewNormalizer.InspectTerminatorAsync(
                        path, requested, maxRecords: null, cancellationToken) is null
                    && await ReadNormalizedAsync() is { } retry)
                {
                    return retry;
                }

                throw;
            }
        }

        var maxRecords = terminator == "\r\n" ? MaxRows + (requested.HasHeader ? 1 : 0) : (int?)null;
        return await ReadNormalizedAsync(maxRecords) ?? throw new CsvPreviewException(
            CsvPreviewFailure.InvalidCsv,
            "Import preview could not safely resolve record terminators. Check the delimiter and quoting settings."
        );

        async Task<CsvImportPreview?> ReadNormalizedAsync(int? maxRecords = null)
        {
            var normalized = await CsvPreviewNormalizer.NormalizeAsync(path, workspace, requested, cancellationToken, maxRecords);
            if (normalized is not { } prepared)
            {
                return null;
            }

            var sniffed = manual ?? await SniffAsync(
                connection, prepared.Path, encoding, requested, cancellationToken, terminator: "\n");
            var preview = await ReadRowsAsync(
                connection, prepared.Path, sniffed, false, "\n", cancellationToken);
            return CheckRecordCount(preview, prepared.Records, sniffed.Configuration.HasHeader);
        }
    }

    private static async Task<List<CsvPreviewAlternative>> ReadAlternativesAsync(
        DuckDBConnection connection,
        string path,
        string workspace,
        List<(DelimitedTextImportConfiguration Configuration, string? Record)> alternatives,
        CancellationToken cancellationToken)
    {
        var choices = new List<CsvPreviewAlternative>();
        foreach (var (configuration, record) in alternatives.Distinct().Take(4))
        {
            try
            {
                var sample = await CsvPreviewNormalizer.NormalizeAsync(
                    path, workspace, configuration, cancellationToken, maxRecords: 3);
                if (sample is not { } prepared)
                {
                    continue;
                }

                // Infer the header from the beginning of the file, never from a later
                // record used to demonstrate the competing escape rules.
                var sniffed = await SniffAsync(
                    connection, prepared.Path, configuration.Encoding, configuration, cancellationToken,
                    terminator: "\n", inferHeader: configuration.Delimiter is not null);
                var samplePath = prepared.Path;
                var display = sniffed;
                if (record is not null)
                {
                    samplePath = Path.Combine(workspace, "alternative.csv");
                    await File.WriteAllTextAsync(samplePath, record + "\n", cancellationToken);
                    display = new SniffedCsv(configuration, sniffed.Columns);
                }

                var preview = await ReadRowsAsync(
                    connection, samplePath, display, false, "\n", cancellationToken);
                choices.Add(new(configuration.Encoding, Configuration: sniffed.Configuration, Rows: preview.Rows));
            }
            catch (Exception exception) when (IsPreviewDataError(exception))
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        return choices;
    }

    private static CsvImportPreview CheckRecordCount(CsvImportPreview preview, long records, bool hasHeader)
    {
        if (preview.Rows.Count != Math.Min(MaxRows, records - (hasHeader ? 1 : 0)))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv, "The preview does not match the inspected records.");
        }

        return preview;
    }

    private static bool IsPreviewDataError(Exception exception) =>
        exception is CsvPreviewException { Failure: CsvPreviewFailure.InvalidCsv }
        || (exception is DuckDBException { ErrorType: DuckDBErrorType.InvalidInput } duckDb
            && !DuckDbCsvRecordLimit.IsExceeded(duckDb));

    private static SniffedColumn[] NormalizeManualColumns(IReadOnlyList<string?> names)
    {
        if (names.Count is < 1 or > MaxColumns
            || names.Any(name => name is not null
                && (name.Length > 255 || name.Any(char.IsControl))))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "Invalid manual import schema."
            );
        }

        var reserved = names.Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var columns = new SniffedColumn[names.Count];

        for (var index = 0; index < names.Count; index++)
        {
            var name = names[index];

            if (!string.IsNullOrWhiteSpace(name) && used.Add(name))
            {
                columns[index] = new SniffedColumn(name, "VARCHAR");
                continue;
            }

            var stem = string.IsNullOrWhiteSpace(name) ? $"Column_{index + 1}" : name;
            var candidate = stem;
            var suffix = 2;

            while (reserved.Contains(candidate) || !used.Add(candidate))
            {
                var ending = $"_{suffix++}";
                var length = Math.Min(stem.Length, 255 - ending.Length);

                if (length < stem.Length && char.IsHighSurrogate(stem[length - 1]))
                {
                    length--;
                }

                candidate = stem[..length] + ending;
            }

            columns[index] = new SniffedColumn(candidate, "VARCHAR");
        }

        return columns;
    }

    private static async Task<SniffedCsv> SniffAsync(
        DuckDBConnection connection,
        string sourcePath,
        CsvFileEncoding encoding,
        DelimitedTextImportConfiguration? requested,
        CancellationToken cancellationToken,
        string? terminator = null,
        bool inferHeader = false)
    {
        await using var command = connection.CreateCommand();

        var dialect = requested is null ? "" : ", " + DialectArguments(requested, includeHeader: !inferHeader);
        var terminatorArgument = terminator is null ? "" : CsvReadSql.TerminatorArgument(terminator);

        command.CommandText = $"""
            SELECT Delimiter, Quote, Escape, HasHeader, SkipRows, to_json(Columns)::VARCHAR
            FROM sniff_csv(
                $sourcePath,
                sample_size = {SampleSize},
                max_line_size = {DuckDbCsvRecordLimit.Bytes},
                skip = 0,
                comment = '',
                strict_mode = true,
                parallel = false
                {dialect}{terminatorArgument}
            );
            """;

        command.Parameters.Add(new DuckDBParameter("sourcePath", DuckDbPath.ForFile(sourcePath)));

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
                "Could not infer the import schema without skipping source rows."
            );
        }

        DelimitedTextImportConfiguration configuration;

        try
        {
            configuration = requested is not null && !inferHeader ? requested : new DelimitedTextImportConfiguration(
                ParseDetectedCharacter(reader.GetString(0)),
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
                "The detected dialect is unsupported. Select the settings manually."
            );
        }

        var columns = JsonSerializer.Deserialize<SniffedColumn[]>(
            reader.GetString(5),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
        ) ?? [];

        if (columns.Length == 0)
        {
            throw new CsvPreviewException(CsvPreviewFailure.InvalidCsv, "No columns were found.");
        }

        if (columns.Length > MaxColumns)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.TooManyColumns,
                $"The detected layout contains {columns.Length} columns. " +
                $"Import supports at most {MaxColumns} columns."
            );
        }

        return new SniffedCsv(configuration, columns);
    }

    private static async Task<CsvImportPreview> ReadRowsAsync(
        DuckDBConnection connection,
        string sourcePath,
        SniffedCsv sniffed,
        bool encodingWasInferred,
        string terminator,
        CancellationToken cancellationToken)
    {
        var schema = string.Join(", ", sniffed.Columns.Select(
            column => $"{SqlLiteral(column.Name)}: 'VARCHAR'"
        ));

        var terminatorArgument = CsvReadSql.TerminatorArgument(terminator);
        await using var command = connection.CreateCommand();

        command.CommandText = $$"""
            SELECT *
            FROM read_csv(
                $sourcePath,
                auto_detect = false,
                max_line_size = {{DuckDbCsvRecordLimit.Bytes}},
                {{DialectArguments(sniffed.Configuration)}},
                columns = { {{schema}} },
                skip = 0,
                comment = '',
                strict_mode = true,
                ignore_errors = false,
                null_padding = false,
                allow_quoted_nulls = false,
                parallel = false{{terminatorArgument}}
            )
            LIMIT {{MaxRows}};
            """;

        command.Parameters.Add(new DuckDBParameter("sourcePath", DuckDbPath.ForFile(sourcePath)));

        using var registration = cancellationToken.Register(
            static state => ((DuckDBCommand)state!).Cancel(),
            command
        );

        cancellationToken.ThrowIfCancellationRequested();

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        if (reader.FieldCount != sniffed.Columns.Length
            || !Enumerable.Range(0, reader.FieldCount).Select(reader.GetName)
                .SequenceEqual(sniffed.Columns.Select(column => column.Name)))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The preview schema does not match the detected columns."
            );
        }

        var columns = sniffed.Columns.Select((column, index) =>
        {
            var suggested = ImportColumnSchema.IsSupportedType(column.Type) ? column.Type : "VARCHAR";
            var selected = sniffed.Configuration.ImportAllColumnsAsText ? "VARCHAR" : suggested;

            return new CsvPreviewColumn(reader.GetName(index), suggested, selected);
        }).ToArray();

        var inference = columns.Select(column => NumericConversion.IsNumeric(column.SuggestedType)
            ? new NumericTypeInference(excelSource: false)
            : null).ToArray();
        var temporal = columns.Select(column => ImportColumnSchema.IsTemporalType(column.SuggestedType)
            ? new ImportColumnDefinition(column.Name, column.SuggestedType)
            : null).ToArray();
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
                var suggested = columns[index].SuggestedType;
                if (temporal[index] is { } target && TemporalText.Convert(value, target, out _) is not null)
                {
                    columns[index] = new CsvPreviewColumn(target.Name, "VARCHAR", "VARCHAR");
                    temporal[index] = null;
                }

                inference[index]?.Observe(value);
                if (inference[index] is not null && !columns[index].NumericPrecisionRisk
                    && NumericConversion.Check(value, suggested, out _) is not null)
                {
                    columns[index] = columns[index] with { NumericPrecisionRisk = true };
                }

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

        for (var index = 0; index < columns.Length; index++)
        {
            if (columns[index].NumericPrecisionRisk)
            {
                var suggested = inference[index]!.Suggest();
                var selected = sniffed.Configuration.ImportAllColumnsAsText ? "VARCHAR" : suggested;
                columns[index] = new CsvPreviewColumn(reader.GetName(index), suggested, selected, true);
            }
        }

        return new CsvImportPreview(
            sniffed.Configuration,
            columns,
            rows,
            truncated,
            encodingWasInferred
        );
    }

    private static string DialectArguments(DelimitedTextImportConfiguration configuration, bool includeHeader = true)
    {
        var header = includeHeader ? $", header = {(configuration.HasHeader ? "true" : "false")}" : "";
        return $"delim = {SqlLiteral(configuration.Delimiter?.ToString() ?? "")}, "
            + $"quote = {SqlLiteral(configuration.Quote?.ToString() ?? "")}, "
            + $"escape = {SqlLiteral(configuration.Escape?.ToString() ?? "")}{header}";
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
        DelimitedTextImportConfiguration Configuration,
        SniffedColumn[] Columns
    );
}
