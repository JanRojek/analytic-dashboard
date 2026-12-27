using System.Text;

using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.DuckDb;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using DuckDB.NET.Data;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Import;

[Collection<ImportPreviewAndValidationCollection>]
public sealed class DuckDbLongPathTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(259)]
    [InlineData(260)]
    [InlineData(262)]
    [InlineData(520)]
    public async Task NativePaths_ShouldSupportCopyAndParquetReads(int length)
    {
        var root = Directory.CreateTempSubdirectory("ap-duckdb-");
        try
        {
            var directory = root.CreateSubdirectory("Łódź");
            while (length - directory.FullName.Length > 180)
            {
                directory = directory.CreateSubdirectory(new string('a', 100));
            }

            var path = Path.Combine(directory.FullName, new string('b', length - directory.FullName.Length - 9)
                + ".parquet");
            Assert.Equal(length, path.Length);
            var native = DuckDbPath.ForFile(path);
            Assert.Equal(native, DuckDbPath.ForFile(native));
            Assert.Equal(OperatingSystem.IsWindows() && length >= 260 ? @"\\?\" + path : path, native);

            await using var db = DuckDbImportConnectionFactory.Create(path, new ImportJobOptions());
            await db.OpenAsync(Ct);
            await using var command = db.CreateCommand();
            command.Parameters.Add(new DuckDBParameter("parquetPath", native));
            command.CommandText = "COPY (SELECT 42::INTEGER AS n) TO $parquetPath (FORMAT PARQUET)";
            await command.ExecuteNonQueryAsync(Ct);
            Assert.True(File.Exists(path));
            var metadata = await ParquetSchemaValidator.ValidateAsync(command, [new("n", "INTEGER")], 1, Ct);
            Assert.Equal(1, metadata.RowCount);
            var row = Assert.Single(await DuckDbRowReader.ReadAsync(db, path, 0, 1, Ct));
            Assert.Equal("42", row["n"]);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(',')]
    [InlineData('\t')]
    public async Task LongStorageRoot_ShouldSupportPreviewValidationImportAndQuality(char delimiter)
    {
        var root = Directory.CreateTempSubdirectory("ap-duckdb-storage-");
        try
        {
            var directory = root.CreateSubdirectory(new string('a', 130)).CreateSubdirectory(new string('b', 130));
            var storage = new LocalFileStorage(directory.FullName);
            await using var scope = fixture.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var importer = ActivatorUtilities.CreateInstance<DuckDbCsvImporter>(services, storage);
            var validator = ActivatorUtilities.CreateInstance<DuckDbCsvImportValidator>(services, storage, importer);
            var preview = ActivatorUtilities.CreateInstance<DuckDbCsvPreviewReader>(services, storage);
            var key = $"datasets/{Guid.NewGuid():N}/source.csv";
            var settings = new DelimitedTextImportConfiguration(delimiter, CsvFileEncoding.Utf8, true, '"', '"', false);
            var plan = new DelimitedTextImportPlan(settings, [new("Id", "INTEGER"), new("Text", "VARCHAR")]);
            var bytes = Encoding.UTF8.GetBytes($"Id{delimiter}Text\n1{delimiter}Łódź\n2{delimiter}\n");
            await storage.SaveAsync(key, new MemoryStream(bytes), Ct);
            Assert.Equal(2, (await preview.ReadAsync(key, settings, null, Ct)).Columns.Count);
            var validation = await validator.ValidateAsync(key, plan, Ct);
            var result = await importer.ImportAsync(key, key[..key.LastIndexOf('/')] + "/attempts",
                plan.WithValidation(validation.RowCount, validation.RepairSummary, validation.ContentSha256), Ct);
            Assert.Equal(2, result.RowCount);
            Assert.Equal(1, result.QualityIssueCount);
            var values = await new DuckDbParquetExecutor(storage).ExecuteAsync(result.StorageKey,
                (db, path, token) => DuckDbRowReader.ReadAsync(db, path, 0, 2, token), Ct);
            Assert.Equal("Łódź", values[0]["Text"]);
            Assert.Null(values[1]["Text"]);
            Assert.Equal(bytes, await storage.ExecuteWithReadLeaseAsync(key, File.ReadAllBytesAsync, Ct));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
