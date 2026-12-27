using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;

using DuckDB.NET.Data;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class ParquetSchemaValidatorTests
{
    [Fact]
    public async Task Validate_ShouldRejectMismatchedMetadataAndLossyTypes()
    {
        var ct = TestContext.Current.CancellationToken;
        var workspace = Directory.CreateTempSubdirectory("parquet-schema-test-");

        try
        {
            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.Parameters.Add(new DuckDBParameter("parquetPath", Path.Combine(workspace.FullName, "data.parquet")));
            command.CommandText = """
                COPY (SELECT 1::UBIGINT AS Id, 9007199254740993::HUGEINT AS Amount,
                             TIMESTAMP '2024-01-02 12:34:56.123'::TIMESTAMP_MS AS Stamp)
                TO $parquetPath (FORMAT parquet);
                """;
            await command.ExecuteNonQueryAsync(ct);

            ImportColumnDefinition[] columns = [new("Id", "UBIGINT"), new("Amount", "DOUBLE"), new("Stamp", "TIMESTAMP_MS")];
            var metadata = await ParquetSchemaValidator.ValidateAsync(command, columns, 1, ct);
            Assert.Equal(1, metadata.RowCount);
            Assert.Equal(3, metadata.ColumnCount);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ParquetSchemaValidator.ValidateAsync(command, columns, 2, ct));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ParquetSchemaValidator.ValidateAsync(command, columns[..2], 1, ct));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ParquetSchemaValidator.ValidateAsync(command, [columns[1], columns[0], columns[2]], 1, ct));

            foreach (var mismatch in new[]
            {
                new ImportColumnDefinition("id", "UBIGINT"),
                new ImportColumnDefinition("Id", "BIGINT"),
                new ImportColumnDefinition("Amount", "HUGEINT"),
                new ImportColumnDefinition("Amount", "UHUGEINT"),
                new ImportColumnDefinition("Stamp", "TIMESTAMP"),
                new ImportColumnDefinition("Stamp", "TIMESTAMPTZ"),
                new ImportColumnDefinition("Stamp", "TIMESTAMP_NS")
            })
            {
                var expected = columns.ToArray();
                var index = Array.FindIndex(expected, c => c.Name.Equals(mismatch.Name, StringComparison.OrdinalIgnoreCase));
                expected[index] = mismatch;
                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    ParquetSchemaValidator.ValidateAsync(command, expected, 1, ct));
            }
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Validate_ShouldCheckDecimalWidthAndScale()
    {
        var ct = TestContext.Current.CancellationToken;
        var workspace = Directory.CreateTempSubdirectory("decimal-schema-test-");
        try
        {
            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.Parameters.Add(new DuckDBParameter("parquetPath", Path.Combine(workspace.FullName, "data.parquet")));
            command.CommandText = """
                COPY (SELECT 9::DECIMAL(1,0) AS a, 1.23::DECIMAL(10,2) AS b, 7::DECIMAL(38,0) AS c)
                TO $parquetPath (FORMAT parquet);
                """;
            await command.ExecuteNonQueryAsync(ct);
            ImportColumnDefinition[] columns =
                [new("a", "DECIMAL(1,0)"), new("b", "DECIMAL(10,2)"), new("c", "DECIMAL(38,0)")];
            await ParquetSchemaValidator.ValidateAsync(command, columns, 1, ct);
            foreach (var type in new[] { "DECIMAL(10,3)", "DECIMAL(11,2)", "DECIMAL(38,2)", "DOUBLE" })
            {
                columns[1] = new("b", type);
                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    ParquetSchemaValidator.ValidateAsync(command, columns, 1, ct));
            }
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }
}
