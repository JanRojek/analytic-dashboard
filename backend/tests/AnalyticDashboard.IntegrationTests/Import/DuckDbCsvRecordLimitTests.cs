using AnalyticDashboard.Infrastructure.Services.Import;

using DuckDB.NET.Data;
using DuckDB.NET.Native;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class DuckDbCsvRecordLimitTests
{
    [Fact]
    public async Task IsExceeded_ShouldIgnoreLimitDiagnosticEmbeddedInOriginalRecord()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var path = Path.GetTempFileName();

        try
        {
            const string text = "A,B\n\"sentinel\n"
                + "Maximum line size of 2000000 bytes exceeded. Actual Size:9999999 bytes.\n\n"
                + "Possible Solution: Change the maximum length size, e.g., max_line_size=10000001\n\n"
                + "  file = fake\nlast\",y,z\n";
            await File.WriteAllTextAsync(path, text, cancellationToken);

            await using var connection = new DuckDBConnection("Data Source=:memory:");
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = $$"""
                SELECT * FROM read_csv(
                    $sourcePath, delim = ',', header = true, strict_mode = true, parallel = false,
                    max_line_size = {{DuckDbCsvRecordLimit.Bytes}}, auto_detect = false,
                    columns = {'A': 'VARCHAR', 'B': 'VARCHAR'}
                );
                """;
            command.Parameters.Add(new DuckDBParameter("sourcePath", path));

            var error = await Assert.ThrowsAsync<DuckDBException>(async () =>
            {
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                await reader.ReadAsync(cancellationToken);
            });

            Assert.Equal(DuckDBErrorType.InvalidInput, error.ErrorType);
            Assert.Contains("Actual Size:9999999", error.Message);
            Assert.Contains("Expected Number of Columns: 2 Found: 3", error.Message);
            Assert.False(DuckDbCsvRecordLimit.IsExceeded(error));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
