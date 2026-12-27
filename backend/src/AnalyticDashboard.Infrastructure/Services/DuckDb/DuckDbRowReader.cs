using System.Globalization;
using DuckDB.NET.Data;

namespace AnalyticDashboard.Infrastructure.Services.DuckDb;

public static class DuckDbRowReader
{
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, string?>>> ReadAsync(
        DuckDBConnection connection,
        string parquetPath,
        int offset,
        int limit,
        CancellationToken cancellationToken)
    {
        parquetPath = DuckDbPath.ForFile(parquetPath);
        var columns = await DuckDbSchema.ReadAsync(connection, parquetPath, cancellationToken);
        return await ReadAsync(connection, parquetPath, offset, limit, columns, cancellationToken);
    }

    internal static async Task<IReadOnlyList<IReadOnlyDictionary<string, string?>>> ReadAsync(
        DuckDBConnection connection,
        string parquetPath,
        int offset,
        int limit,
        IReadOnlyList<DuckDbColumn> columns,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        var projection = columns.Any(column => column.IsDecimal || column.IsTemporal)
            ? string.Join(", ", columns.Select(column => column.IsDecimal || column.IsTemporal
                ? $"{column.AsText(column.QuotedName)} AS {column.QuotedName}"
                : column.QuotedName))
            : "*";

        command.CommandText = $"""
            SELECT {projection}
            FROM read_parquet($parquetPath)
            LIMIT $limit
            OFFSET $offset;
        """;

        command.Parameters.AddRange(
        [
            new DuckDBParameter("parquetPath", parquetPath),
            new DuckDBParameter("limit", limit),
            new DuckDBParameter("offset", offset)
        ]);

        await using var reader = await command.ExecuteReaderAsync(
            cancellationToken
        );

        var rows = new List<IReadOnlyDictionary<string, string?>>();

        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new Dictionary<string, string?>();

            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] = reader.IsDBNull(i)
                    ? null
                    : Convert.ToString(
                        reader.GetValue(i),
                        CultureInfo.InvariantCulture
                    );
            }

            rows.Add(row);
        }

        return rows;
    }
}
