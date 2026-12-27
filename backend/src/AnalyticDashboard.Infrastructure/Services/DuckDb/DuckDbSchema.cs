using DuckDB.NET.Data;

namespace AnalyticDashboard.Infrastructure.Services.DuckDb;

internal static class DuckDbSchema
{
    public static async Task<IReadOnlyList<DuckDbColumn>> ReadAsync(
        DuckDBConnection connection,
        string parquetPath,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();

        command.CommandText = """
            DESCRIBE
            SELECT *
            FROM read_parquet($parquetPath);
        """;

        command.Parameters.Add(
            new DuckDBParameter(
                "parquetPath",
                parquetPath
            )
        );

        await using var reader = await command.ExecuteReaderAsync(
            cancellationToken
        );

        var columns = new List<DuckDbColumn>();

        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(
                new DuckDbColumn(
                    reader.GetString(0),
                    reader.GetString(1)
                )
            );
        }

        return columns;
    }
}
