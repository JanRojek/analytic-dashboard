using System.Globalization;

using AnalyticDashboard.Domain.ValueObjects;

using AnalyticDashboard.Infrastructure.Services.DuckDb;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed class XlsxParquetWriter
{
    private readonly XlsxWorkbookReader _workbookReader;
    private readonly ImportJobOptions _options;
    private readonly ILogger<XlsxParquetWriter> _logger;

    public XlsxParquetWriter(
        XlsxWorkbookReader workbookReader,
        IOptions<ImportJobOptions> options,
        ILogger<XlsxParquetWriter> logger)
    {
        _workbookReader = workbookReader;
        _options = options.Value;
        _logger = logger;
    }

    public Task<ImportMetadata> WriteAsync(
        string sourcePath,
        string parquetPath,
        XlsxImportPlan plan,
        CancellationToken cancellationToken)
    {
        return WriteAsync(
            (snapshotPath, ct) => Task.FromResult(XlsxSourceSnapshot.CopyAndHash(sourcePath, snapshotPath, ct)),
            parquetPath,
            plan,
            cancellationToken
        );
    }

    public async Task<ImportMetadata> WriteAsync(
        Func<string, CancellationToken, Task<string>> copySourceAsync,
        string parquetPath,
        XlsxImportPlan plan,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (plan.ValidatedRowCount is null || plan.ValidatedSourceSha256 is null)
        {
            throw new InvalidDataException("A validated XLSX import plan is required.");
        }

        if (!ImportColumnSchema.HasSupportedTypes(plan.Columns))
        {
            throw new InvalidDataException("The import plan contains unsupported column types.");
        }

        _workbookReader.Resources.CheckRange(plan.Configuration);

        var destination = Path.GetFullPath(parquetPath);
        var directory = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("A Parquet file path is required.", nameof(parquetPath));

        if (File.Exists(destination))
        {
            throw new IOException("The Parquet destination already exists.");
        }

        // Keep the output private until all checks succeed. The temporary
        // directory is on the same filesystem as the destination.
        var workspace = Directory.CreateDirectory(Path.Combine(
            directory,
            $".aperture-xlsx-{Guid.NewGuid():N}"
        ));

        try
        {
            var snapshotPath = Path.Combine(workspace.FullName, "source.xlsx");
            var snapshotDigest = await copySourceAsync(snapshotPath, cancellationToken);

            if (!string.Equals(snapshotDigest, plan.ValidatedSourceSha256, StringComparison.Ordinal))
            {
                throw new InvalidDataException("The XLSX source no longer matches the validated digest.");
            }

            var tempParquetPath = Path.Combine(workspace.FullName, "data.parquet");
            var metadata = await ConvertAsync(
                snapshotPath,
                tempParquetPath,
                plan,
                cancellationToken
            );

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempParquetPath, destination);

            return metadata;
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
                    "Could not delete XLSX conversion workspace. ErrorType {ErrorType}.",
                    exception.GetType().Name
                );
            }
        }
    }

    private async Task<ImportMetadata> ConvertAsync(
        string snapshotPath,
        string parquetPath,
        XlsxImportPlan plan,
        CancellationToken cancellationToken)
    {
        await using var connection = DuckDbImportConnectionFactory.Create(parquetPath, _options);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();

        // The intermediate table only contains strings and NULLs. Its schema
        // matches the appender overloads regardless of the user-selected types.
        var stagingColumns = Enumerable.Range(0, plan.Columns.Count)
            .Select(index => $"{StagingColumn(index)} VARCHAR");
        command.CommandText = $"CREATE TABLE xlsx_rows ({string.Join(", ", stagingColumns)});";
        await command.ExecuteNonQueryAsync(cancellationToken);

        var rowsWritten = AppendRows(connection, snapshotPath, plan, cancellationToken);

        if (rowsWritten != plan.ValidatedRowCount)
        {
            throw new InvalidDataException("The XLSX row count no longer matches the validated plan.");
        }

        using var registration = cancellationToken.Register(
            static state => ((DuckDBCommand)state!).Cancel(),
            command
        );

        cancellationToken.ThrowIfCancellationRequested();

        var projection = plan.Columns.Select((column, index) =>
            $"{TemporalText.Projection(StagingColumn(index), column.Type)} AS {QuoteIdentifier(column.Name)}");
        command.CommandText = $"""
            COPY (
                SELECT {string.Join(", ", projection)}
                FROM xlsx_rows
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
        await command.ExecuteNonQueryAsync(cancellationToken);

        return await ParquetSchemaValidator.ValidateAsync(
            command, plan.Columns, rowsWritten, cancellationToken);
    }

    private int AppendRows(
        DuckDBConnection connection,
        string snapshotPath,
        XlsxImportPlan plan,
        CancellationToken cancellationToken)
    {
        var configuration = plan.Configuration;
        var range = configuration.Range;
        var firstDataRow = range.StartRow + (configuration.HasHeader ? 1 : 0);
        var values = new string?[plan.Columns.Count];

        using var cells = XlsxPreparedCellReader.ReadCells(
            _workbookReader,
            snapshotPath,
            plan,
            cancellationToken
        ).GetEnumerator();

        var hasCell = cells.MoveNext();
        var rowsWritten = 0;

        using var appender = connection.CreateAppender("xlsx_rows");

        for (var rowIndex = firstDataRow; rowIndex <= range.EndRow; rowIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Array.Clear(values);

            while (hasCell && cells.Current.Cell.Row == rowIndex)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var cell = cells.Current.Cell;
                var columnIndex = cell.Column - range.StartColumn;
                var conversion = XlsxValueConverter.Convert(cell, plan.Columns[columnIndex]);

                if (conversion.Issue is not null)
                {
                    throw new InvalidDataException("An XLSX value no longer matches the validated schema.");
                }

                values[columnIndex] = conversion.Value;
                hasCell = cells.MoveNext();
            }

            // Missing cells and even wholly missing rows are represented
            // explicitly as NULL. Finish one appender row before cancellation.
            var row = appender.CreateRow();

            foreach (var value in values)
            {
                if (value is null)
                {
                    row.AppendNullValue();
                }
                else
                {
                    row.AppendValue(value);
                }
            }

            row.EndRow();
            rowsWritten++;
        }

        if (hasCell)
        {
            throw new InvalidDataException("An XLSX cell is outside the validated data range.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        return rowsWritten;
    }

    private static string StagingColumn(int index) =>
        "c" + index.ToString(CultureInfo.InvariantCulture);

    private static string QuoteIdentifier(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"") + "\"";
}
