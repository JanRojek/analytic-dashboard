using System.Globalization;

using AnalyticDashboard.Domain.ValueObjects;

using DuckDB.NET.Data;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class ParquetSchemaValidator
{
    public static async Task<ImportMetadata> ValidateAsync(
        DuckDBCommand command,
        IReadOnlyList<ImportColumnDefinition> columns,
        long expectedRowCount,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        command.CommandText = "SELECT num_rows FROM parquet_file_metadata($parquetPath);";
        var rowCount = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken),
            CultureInfo.InvariantCulture
        );

        if (rowCount < 0 || rowCount != expectedRowCount)
        {
            throw new InvalidDataException("The Parquet row count does not match the import schema.");
        }

        command.CommandText = """
            SELECT name, type, converted_type, duckdb_type, logical_type, num_children, precision, scale, type_length
            FROM parquet_schema($parquetPath)
            ORDER BY column_id;
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        if (!await reader.ReadAsync(cancellationToken)
            || !reader.IsDBNull(1)
            || reader.IsDBNull(5)
            || reader.GetInt64(5) != columns.Count)
        {
            throw new InvalidDataException("The Parquet column count does not match the import schema.");
        }

        foreach (var column in columns)
        {
            if (!await reader.ReadAsync(cancellationToken)
                || reader.GetString(0) != column.Name
                || reader.IsDBNull(1)
                || reader.IsDBNull(3)
                || !reader.IsDBNull(5)
                || !MatchesType(
                    column.Type,
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(6) ? null : reader.GetInt64(6),
                    reader.IsDBNull(7) ? null : reader.GetInt64(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8)))
            {
                throw new InvalidDataException("The Parquet schema does not match the import schema.");
            }
        }

        if (await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidDataException("The Parquet contains unexpected columns.");
        }

        return new ImportMetadata(rowCount, columns.Count);
    }

    private static bool MatchesType(
        string expected,
        string physical,
        string? converted,
        string actual,
        string? logical,
        long? precision,
        long? scale,
        string? typeLength)
    {
        if (!ImportColumnSchema.IsSupportedType(expected))
        {
            return false;
        }

        // DuckDB reads millisecond timestamps as TIMESTAMP. Check the stored unit as well.
        if (expected is "TIMESTAMP_S" or "TIMESTAMP_MS" or "TIMESTAMP")
        {
            return physical == "INT64" && actual == "TIMESTAMP" && logical is not null
                && (converted == "TIMESTAMP_MICROS"
                    || expected != "TIMESTAMP" && converted == "TIMESTAMP_MILLIS");
        }

        if (expected is "TIMESTAMPTZ" or "TIMESTAMP WITH TIME ZONE")
        {
            return physical == "INT64" && actual == "TIMESTAMP WITH TIME ZONE"
                && converted == "TIMESTAMP_MICROS" && logical is not null;
        }

        if (actual != expected)
        {
            return false;
        }

        if (DecimalType.TryParse(expected, out var decimalType))
        {
            var expectedPhysical = decimalType.Precision switch
            {
                <= 9 => "INT32",
                <= 18 => "INT64",
                _ => "FIXED_LEN_BYTE_ARRAY"
            };
            return physical == expectedPhysical
                && (physical != "FIXED_LEN_BYTE_ARRAY" || typeLength == "16")
                && converted == "DECIMAL"
                && precision == decimalType.Precision && scale == decimalType.Scale
                && logical == FormattableString.Invariant($"DecimalType(scale={scale}, precision={precision})");
        }

        return expected switch
        {
            "VARCHAR" => physical == "BYTE_ARRAY" && converted == "UTF8",
            "BOOLEAN" or "FLOAT" or "DOUBLE" => physical == expected && converted is null && logical is null,
            "TINYINT" => physical == "INT32" && converted == "INT_8",
            "SMALLINT" => physical == "INT32" && converted == "INT_16",
            "INTEGER" => physical == "INT32" && converted == "INT_32",
            "BIGINT" => physical == "INT64" && converted == "INT_64",
            "UTINYINT" => physical == "INT32" && converted == "UINT_8",
            "USMALLINT" => physical == "INT32" && converted == "UINT_16",
            "UINTEGER" => physical == "INT32" && converted == "UINT_32",
            "UBIGINT" => physical == "INT64" && converted == "UINT_64",
            "DATE" => physical == "INT32" && converted == "DATE",
            "TIME" => physical == "INT64" && converted == "TIME_MICROS" && logical is not null,
            "TIMESTAMP_NS" => physical == "INT64" && converted is null && logical is not null,
            _ => false
        };
    }
}
