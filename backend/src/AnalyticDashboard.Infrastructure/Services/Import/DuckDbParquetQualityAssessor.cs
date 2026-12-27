using AnalyticDashboard.Infrastructure.Services.DuckDb;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class DuckDbParquetQualityAssessor
{
    private static readonly TimeSpan QualityAssessmentTimeout = TimeSpan.FromSeconds(30);

    public static async Task<int?> TryAssessAsync(
        string parquetPath,
        int rowCount,
        ImportJobOptions options,
        TimeProvider timeProvider,
        ILogger logger,
        CancellationToken cancellationToken,
        string? workspace = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (rowCount == 0)
        {
            return 0;
        }

        using var timeout = new CancellationTokenSource(QualityAssessmentTimeout, timeProvider);
        using var assessment = CancellationTokenSource.CreateLinkedTokenSource(
            timeout.Token,
            cancellationToken
        );

        try
        {
            var count = await AssessQualityAsync(parquetPath, rowCount, options, assessment.Token, workspace);
            assessment.Token.ThrowIfCancellationRequested();

            return count;
        }
        catch (Exception exception) when (exception is DuckDBException or IOException
            || exception is OperationCanceledException && timeout.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning(
                "Dataset quality assessment did not finish. TimedOut {TimedOut}. ErrorType {ErrorType}.",
                timeout.IsCancellationRequested,
                exception.GetType().Name
            );

            return null;
        }
    }

    private static async Task<int> AssessQualityAsync(
        string parquetPath,
        int rowCount,
        ImportJobOptions options,
        CancellationToken cancellationToken,
        string? workspace)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var workingPath = workspace is null ? parquetPath : Path.Combine(workspace, "data.parquet");
        await using var connection = DuckDbImportConnectionFactory.Create(workingPath, options);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        using var registration = cancellationToken.Register(
            static state => ((DuckDBCommand)state!).Cancel(),
            command
        );
        cancellationToken.ThrowIfCancellationRequested();

        command.Parameters.Add(new DuckDBParameter("parquetPath", DuckDbPath.ForFile(parquetPath)));

        // DuckDB writes null counts per column chunk. Missing statistics require reading the data.
        command.CommandText = """
            SELECT CASE WHEN count(*) > 0 AND count(stats_null_count) = count(*)
                THEN count(DISTINCT column_id) FILTER (WHERE stats_null_count > 0)
                END
            FROM parquet_metadata($parquetPath);
            """;

        var count = await command.ExecuteScalarAsync(cancellationToken);
        if (count is long issueCount)
        {
            return checked((int)issueCount);
        }

        cancellationToken.ThrowIfCancellationRequested();
        command.CommandText = """
            SELECT count(COLUMNS(*))
            FROM read_parquet($parquetPath);
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);

        var missingColumns = 0;
        for (var index = 0; index < reader.FieldCount; index++)
        {
            if (reader.GetInt64(index) < rowCount)
            {
                missingColumns++;
            }
        }

        return missingColumns;
    }
}
