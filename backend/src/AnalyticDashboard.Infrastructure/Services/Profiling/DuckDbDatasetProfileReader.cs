using System.Globalization;
using AnalyticDashboard.Application.Profiling;
using AnalyticDashboard.Infrastructure.Services.DuckDb;
using DuckDB.NET.Data;

namespace AnalyticDashboard.Infrastructure.Services.Profiling;

public sealed class DuckDbDatasetProfileReader
    : IDatasetProfileReader
{
    private readonly DuckDbParquetExecutor _executor;

    public DuckDbDatasetProfileReader(
        DuckDbParquetExecutor executor)
    {
        _executor = executor;
    }

    public async Task<DatasetProfile> ReadProfileAsync(
        Guid datasetId,
        string name,
        string originalFileName,
        string storageKey,
        int rowCount,
        int columnCount,
        CancellationToken cancellationToken)
    {
        return await _executor.ExecuteAsync<DatasetProfile>(
            storageKey,
            async (connection, parquetPath, ct) =>
            {
                var schema = await DuckDbSchema.ReadAsync(connection, parquetPath, ct);
                var columns = await ReadColumnProfilesAsync(connection, parquetPath, schema, ct);

                var preview = await DuckDbRowReader.ReadAsync(
                    connection,
                    parquetPath,
                    offset: 0,
                    limit: 10,
                    schema,
                    ct
                );

                return new DatasetProfile(
                    datasetId,
                    name,
                    originalFileName,
                    rowCount,
                    columnCount,
                    columns,
                    preview
                );
            },
            cancellationToken
        );
    }

    private static async Task<IReadOnlyList<ColumnProfile>> ReadColumnProfilesAsync(
        DuckDBConnection connection,
        string parquetPath,
        IReadOnlyList<DuckDbColumn> schema,
        CancellationToken cancellationToken)
    {

        var profiles = new List<ColumnProfile>(
            schema.Count
        );

        foreach (var column in schema)
        {
            var profile = await ReadColumnProfileAsync(
                connection,
                parquetPath,
                column,
                cancellationToken
            );

            profiles.Add(profile);
        }

        return profiles;
    }

    private static async Task<ColumnProfile>
        ReadColumnProfileAsync(
            DuckDBConnection connection,
            string parquetPath,
            DuckDbColumn column,
            CancellationToken cancellationToken)
    {
        var quotedColumn = column.QuotedName;

        if (column.IsNumeric() || column.IsTemporal)
        {
            await using var command =
                connection.CreateCommand();

            var averageExpression = column.IsTemporal ? "NULL" : column.IsExact
                ? $"CAST({column.SumExpression} AS VARCHAR)"
                : $"AVG({quotedColumn})";
            command.CommandText = $"""
                SELECT
                    COUNT(*) FILTER (
                        WHERE {quotedColumn} IS NULL
                    ),
                    {column.AsText($"MIN({quotedColumn})")},
                    {column.AsText($"MAX({quotedColumn})")},
                    {averageExpression},
                    COUNT({quotedColumn})
                FROM read_parquet($parquetPath);
                """;

            command.Parameters.Add(
                new DuckDBParameter(
                    "parquetPath",
                    parquetPath
                )
            );

            await using var reader =
                await command.ExecuteReaderAsync(
                    cancellationToken
                );

            await reader.ReadAsync(
                cancellationToken
            );

            double? average = null;
            string? exactAverage = null;
            var approximate = false;
            if (!reader.IsDBNull(3))
            {
                if (column.IsExact)
                {
                    var sum = ExactSum.Read(reader.GetString(3), reader.GetInt64(4));
                    (average, exactAverage, approximate) = sum.Average(column.Scale);
                }
                else
                {
                    average = reader.GetDouble(3);
                }
            }

            var nonFinite = average is { } value && !double.IsFinite(value);
            return new ColumnProfile(
                column.Name,
                column.IsTemporal ? "date" : "number",
                Convert.ToInt32(
                    reader.GetValue(0),
                    CultureInfo.InvariantCulture
                ),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                nonFinite ? null : average,
                approximate,
                exactAverage,
                nonFinite ? "NonFiniteAggregate" : null
            );
        }

        var nullCount = await ReadNullCountAsync(
            connection,
            parquetPath,
            quotedColumn,
            cancellationToken
        );

        return new ColumnProfile(
            column.Name,
            "text",
            nullCount,
            null,
            null,
            null
        );
    }

    private static async Task<int> ReadNullCountAsync(
        DuckDBConnection connection,
        string parquetPath,
        string quotedColumn,
        CancellationToken cancellationToken)
    {
        await using var command =
            connection.CreateCommand();

        command.CommandText = $"""
            SELECT COUNT(*)
            FROM read_parquet($parquetPath)
            WHERE {quotedColumn} IS NULL;
            """;

        command.Parameters.Add(
            new DuckDBParameter(
                "parquetPath",
                parquetPath
            )
        );

        var value = await command.ExecuteScalarAsync(
            cancellationToken
        );

        return Convert.ToInt32(
            value,
            CultureInfo.InvariantCulture
        );
    }
}
