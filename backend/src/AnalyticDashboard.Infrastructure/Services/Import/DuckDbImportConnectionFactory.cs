using AnalyticDashboard.Infrastructure.Services.DuckDb;
using DuckDB.NET.Data;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class DuckDbImportConnectionFactory
{
    public static DuckDBConnection Create(string parquetPath, ImportJobOptions options)
    {
        var connectionString = new DuckDBConnectionStringBuilder
        {
            DataSource = DuckDBConnectionStringBuilder.InMemoryDataSource,
            ["threads"] = options.DuckDbThreads,
            ["memory_limit"] = $"{options.DuckDbMemoryLimitMb}MiB",
            ["max_temp_directory_size"] = $"{options.DuckDbMaxTempDirectorySizeMb}MiB",
            ["temp_directory"] = DuckDbPath.ForSpillDirectory(Path.Combine(Path.GetDirectoryName(parquetPath)!, "spill")),
            ["preserve_insertion_order"] = true
        };

        return new DuckDBConnection(connectionString.ConnectionString);
    }
}
