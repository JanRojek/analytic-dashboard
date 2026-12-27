using System.Text;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.DuckDb;
using DuckDB.NET.Data;
using AnalyticDashboard.Infrastructure.Services.Import;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Import;

[Collection<ImportPreviewAndValidationCollection>]
public sealed class DuckDbCsvImporterTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public DuckDbCsvImporterTests(
        ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task TemporalRead_ShouldKeepLegacyEndOfDayAndIgnoreLocalTimeZone()
    {
        var workspace = Directory.CreateTempSubdirectory("temporal-read-");
        try
        {
            var path = Path.Combine(workspace.FullName, "legacy.parquet");
            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SET TimeZone = 'America/Los_Angeles'";
            await command.ExecuteNonQueryAsync(CancellationToken);
            command.CommandText = """
                COPY (SELECT TIME '24:00:00' AS clock,
                    TIMESTAMP_NS '1969-12-31 23:59:59.999999999' AS nanos,
                    TIMESTAMPTZ '2024-01-02 12:00:00.123456+05:30' AS instant)
                TO $path (FORMAT parquet)
                """;
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(path)));
            await command.ExecuteNonQueryAsync(CancellationToken);
            var row = Assert.Single(await AnalyticDashboard.Infrastructure.Services.DuckDb.DuckDbRowReader.ReadAsync(
                connection, path, 0, 1, CancellationToken));
            Assert.Equal("24:00:00", row["clock"]);
            Assert.Equal("1969-12-31T23:59:59.999999999", row["nanos"]);
            Assert.Equal("2024-01-02T06:30:00.123456Z", row["instant"]);
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Import_ShouldPreserveShortDecimalSpellingsAtTheFastPathBoundary()
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        var importer = scope.ServiceProvider.GetRequiredService<DuckDbCsvImporter>();
        var directory = $"tests/duckdb/{Guid.NewGuid():N}";
        var source = directory + "/source.csv";
        var config = new DelimitedTextImportConfiguration(',', CsvFileEncoding.Utf8, true, '"', '"', false);
        var plan = new DelimitedTextImportPlan(config, [new("FloatValue", "FLOAT"), new("DoubleValue", "DOUBLE")]);
        var rows = new (string Single, string Double)[]
        {
            ("999999", "999999999999999"),
            ("9999.9", "9999999999999.9"),
            ("0.0001", "0.0000000000001"),
            ("-99999", "-99999999999999"),
            ("0.1000", "0.1000000000000"),
            ("-0.00", "-0.000000000000"),
            ("1.2345", "1.2345678901234"),
            ("9.9999", "9.9999999999999"),
            ("12.0", "1.2000e1"),
            ("-0.01", "-0.00000000001")
        };

        try
        {
            var text = "FloatValue,DoubleValue\n" + string.Concat(rows.Select(row => $"{row.Single},{row.Double}\n"));
            await storage.SaveAsync(source, new MemoryStream(Encoding.UTF8.GetBytes(text)), CancellationToken);
            var result = await importer.ImportAsync(source, directory, plan.WithValidation(rows.Length), CancellationToken);
            await using var file = await storage.OpenReadAsync(result.StorageKey, CancellationToken);
            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM read_parquet($path)";
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(Assert.IsType<FileStream>(file).Name)));
            await using var reader = await command.ExecuteReaderAsync(CancellationToken);
            foreach (var row in rows)
            {
                Assert.True(await reader.ReadAsync(CancellationToken));
                var expectedSingle = float.Parse(row.Single, System.Globalization.CultureInfo.InvariantCulture);
                var expectedDouble = double.Parse(row.Double, System.Globalization.CultureInfo.InvariantCulture);
                Assert.Equal(BitConverter.SingleToInt32Bits(expectedSingle), BitConverter.SingleToInt32Bits(reader.GetFloat(0)));
                Assert.Equal(BitConverter.DoubleToInt64Bits(expectedDouble), BitConverter.DoubleToInt64Bits(reader.GetDouble(1)));
            }
            Assert.False(await reader.ReadAsync(CancellationToken));
        }
        finally
        {
            await storage.DeleteDirectoryAsync(directory, CancellationToken);
        }
    }

    [Theory]
    [InlineData(',')]
    [InlineData('\t')]
    public async Task Import_ShouldValidateNumericBooleansAndReadExactFloatingPointValues(char delimiter)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        var importer = scope.ServiceProvider.GetRequiredService<DuckDbCsvImporter>();
        var directory = $"tests/duckdb/{Guid.NewGuid():N}";
        var source = directory + "/source.csv";
        var configuration = new DelimitedTextImportConfiguration(
            delimiter, CsvFileEncoding.Utf8, true, '"', '"', false);
        var plan = new DelimitedTextImportPlan(configuration,
            [new("Flag", "BOOLEAN"), new("SingleValue", "FLOAT"), new("DoubleValue", "DOUBLE")]);
        var header = $"Flag{delimiter}SingleValue{delimiter}DoubleValue\n";

        try
        {
            var valid = header
                + $"1e0{delimiter}0.1{delimiter}0.125\n"
                + $"0.0{delimiter}16777216{delimiter}9007199254740992\n"
                + $"\" \tYeS \"{delimiter}1e-45{delimiter}5e-324\n"
                + $" n {delimiter}-0.0{delimiter}-0\n"
                + $"{delimiter}{delimiter}\n";
            await storage.SaveAsync(source, new MemoryStream(Encoding.UTF8.GetBytes(valid)), CancellationToken);
            var result = await importer.ImportAsync(
                source, directory, plan.WithValidation(5), CancellationToken);
            await using var parquet = await storage.OpenReadAsync(result.StorageKey, CancellationToken);
            var path = Assert.IsType<FileStream>(parquet).Name;
            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM read_parquet($path)";
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(path)));
            await using var reader = await command.ExecuteReaderAsync(CancellationToken);

            Assert.True(await reader.ReadAsync(CancellationToken));
            Assert.True(reader.GetBoolean(0));
            Assert.Equal(0.1f, reader.GetFloat(1));
            Assert.Equal(0.125d, reader.GetDouble(2));
            Assert.True(await reader.ReadAsync(CancellationToken));
            Assert.False(reader.GetBoolean(0));
            Assert.Equal(16777216f, reader.GetFloat(1));
            Assert.Equal(9007199254740992d, reader.GetDouble(2));
            Assert.True(await reader.ReadAsync(CancellationToken));
            Assert.Equal(float.Epsilon, reader.GetFloat(1));
            Assert.Equal(double.Epsilon, reader.GetDouble(2));
            Assert.True(await reader.ReadAsync(CancellationToken));
            Assert.True(float.IsNegative(reader.GetFloat(1)));
            Assert.True(double.IsNegative(reader.GetDouble(2)));
            Assert.True(await reader.ReadAsync(CancellationToken));
            Assert.All(Enumerable.Range(0, 3), index => Assert.True(reader.IsDBNull(index)));

            var invalid = header
                + $"2{delimiter}16777217{delimiter}9007199254740993\n"
                + $"-1{delimiter}0.100000001{delimiter}1e23\n"
                + $"0.5{delimiter}1e-46{delimiter}1e-350\n"
                + $"1{delimiter}\"\"{delimiter}NaN\n";
            var invalidKey = directory + "/invalid.csv";
            await storage.SaveAsync(invalidKey, new MemoryStream(Encoding.UTF8.GetBytes(invalid)), CancellationToken);
            var rejected = await Assert.ThrowsAsync<DelimitedValueValidationException>(() =>
                importer.ImportAsync(invalidKey, directory, plan.WithValidation(4), CancellationToken));
            Assert.Equal(11, rejected.Diagnostics.IssueCount);
            Assert.Equal(3, rejected.Diagnostics.Issues.Count(issue => issue.TargetType == "BOOLEAN"));
        }
        finally
        {
            await storage.DeleteDirectoryAsync(directory, CancellationToken);
        }
    }

    [Theory]
    [InlineData(',')]
    [InlineData('\t')]
    public async Task Import_ShouldPreserveWideDecimalsAcrossProjectionPaths(char delimiter)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        var validator = scope.ServiceProvider.GetRequiredService<ICsvImportValidator>();
        var importer = scope.ServiceProvider.GetRequiredService<DuckDbCsvImporter>();
        var directory = $"datasets/{Guid.NewGuid():N}/decimal";
        var source = directory + "/source.csv";
        var configuration = new DelimitedTextImportConfiguration(
            delimiter, CsvFileEncoding.Utf8, true, '"', '"', false);
        var plan = new DelimitedTextImportPlan(configuration, [new("Amount", "DECIMAL(38,2)"), new("Id", "BIGINT")]);
        var rows = new (string Input, string? Expected)[]
        {
            ("123456789012345.67", "123456789012345.67"),
            ("1234567890123456.78", "1234567890123456.78"),
            ("-123456789012345.67", "-123456789012345.67"),
            ("999999999999999999999999999999999999.99", "999999999999999999999999999999999999.99"),
            ("-999999999999999999999999999999999999.99", "-999999999999999999999999999999999999.99"),
            ("-0.01", "-0.01"),
            ("0.00", "0.00"),
            ("-12345678901234567890123456789012345678e-2", "-123456789012345678901234567890123456.78"),
            ("", null)
        };

        try
        {
            var text = $"Amount{delimiter}Id\n"
                + string.Concat(rows.Select((row, i) => $"{row.Input}{delimiter}{i}\n"));
            await storage.SaveAsync(source, new MemoryStream(Encoding.UTF8.GetBytes(text)), CancellationToken);
            var validation = await validator.ValidateAsync(source, plan, CancellationToken);
            var validated = plan.WithValidation(validation.RowCount, validation.RepairSummary, validation.ContentSha256);
            var result = await importer.ImportAsync(source, directory, validated, CancellationToken);
            await using var parquet = await storage.OpenReadAsync(result.StorageKey, CancellationToken);
            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT typeof(Amount), Amount::VARCHAR FROM read_parquet($path)";
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(Assert.IsType<FileStream>(parquet).Name)));
            await using var reader = await command.ExecuteReaderAsync(CancellationToken);

            foreach (var row in rows)
            {
                Assert.True(await reader.ReadAsync(CancellationToken));
                Assert.Equal("DECIMAL(38,2)", reader.GetString(0));
                Assert.Equal(row.Expected, reader.IsDBNull(1) ? null : reader.GetString(1));
            }

            Assert.False(await reader.ReadAsync(CancellationToken));

            var invalid = directory + "/invalid.csv";
            var bad = $"Amount{delimiter}Id\n-0.00{delimiter}1\n"
                + $"123456789012345678901234567890123456.789{delimiter}2\n1e36{delimiter}3\n";
            await storage.SaveAsync(invalid, new MemoryStream(Encoding.UTF8.GetBytes(bad)), CancellationToken);
            var rejected = await Assert.ThrowsAsync<DelimitedValueValidationException>(() =>
                validator.ValidateAsync(invalid, plan, CancellationToken));
            Assert.Collection(rejected.Diagnostics.Issues,
                issue => Assert.Equal((2L, "NumericPrecisionLoss"), (issue.RecordNumber, issue.Kind)),
                issue => Assert.Equal((3L, "NumericPrecisionLoss"), (issue.RecordNumber, issue.Kind)),
                issue => Assert.Equal((4L, "NumericOutOfRange"), (issue.RecordNumber, issue.Kind)));
        }
        finally
        {
            await storage.DeleteDirectoryAsync(directory, CancellationToken);
        }
    }

    [Theory]
    [InlineData(',')]
    [InlineData('\t')]
    public async Task Import_ShouldMatchCanonicalUtcAndNormalizedOffsetsIncludingNullColumns(char delimiter)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var importer = scope.ServiceProvider.GetRequiredService<DuckDbCsvImporter>();
        var workspace = Directory.CreateTempSubdirectory("utc-projection-");
        try
        {
            var rows = new (string Canonical, string Mixed)[]
            {
                ("0001-01-01T00:00:00.000000Z", "0001-01-01T14:00:00+14:00"),
                ("9999-12-31T23:59:59.999999Z", "9999-12-31T09:59:59.999999-14:00"),
                ("1969-12-31T23:59:59.999999Z", "1970-01-01T05:29:59.999999+05:30"),
                ("2024-02-29T01:02:03.123456Z", "2024-02-29T01:02:03.123456Z"),
                ("2024-02-29T01:02:03.000000Z", "2024-02-29 01:02:03z")
            };
            var source = Path.Combine(workspace.FullName, "values.csv");
            var parquet = Path.Combine(workspace.FullName, "values.parquet");
            var text = $"Utc{delimiter}Mixed{delimiter}Missing\n"
                + string.Concat(rows.Select(row => $"{row.Canonical}{delimiter}{row.Mixed}{delimiter}\n"));
            await File.WriteAllTextAsync(source, text, CancellationToken);

            var configuration = new DelimitedTextImportConfiguration(
                delimiter, CsvFileEncoding.Utf8, true, '"', '"', false);
            var utc = new ImportColumnDefinition("Utc", "TIMESTAMPTZ");
            var plan = new DelimitedTextImportPlan(configuration,
                [utc, new("Mixed", "TIMESTAMPTZ"), new("Missing", "TIMESTAMPTZ")]);
            await importer.ConvertToParquetAsync(source, parquet, plan, "\n", rows.Length, CancellationToken);

            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT epoch_us(Utc), epoch_us(Mixed), Missing, typeof(Missing)
                FROM read_parquet($path)
                """;
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(parquet)));
            await using var reader = await command.ExecuteReaderAsync(CancellationToken);
            foreach (var row in rows)
            {
                Assert.Null(TemporalText.Convert(row.Mixed, utc, out var normalized));
                Assert.Equal(row.Canonical, normalized);
                var expected = DateTimeOffset.Parse(row.Canonical, System.Globalization.CultureInfo.InvariantCulture);
                Assert.True(await reader.ReadAsync(CancellationToken));
                Assert.Equal((expected.UtcTicks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMicrosecond,
                    reader.GetInt64(0));
                Assert.Equal(reader.GetInt64(0), reader.GetInt64(1));
                Assert.True(reader.IsDBNull(2));
                Assert.Equal("TIMESTAMP WITH TIME ZONE", reader.GetString(3));
            }

            Assert.False(await reader.ReadAsync(CancellationToken));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(19)]
    [InlineData(38)]
    public async Task Import_ShouldPreserveDecimalLimitsAndScaleInParquet(int scale)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var importer = scope.ServiceProvider.GetRequiredService<DuckDbCsvImporter>();
        var workspace = Directory.CreateTempSubdirectory("decimal-projection-");
        try
        {
            var type = $"DECIMAL(38,{scale})";
            var digits = new string('9', 38);
            var maximum = scale == 0 ? digits : digits.Insert(38 - scale, ".");
            var input = scale == 38 ? "0" + maximum : maximum;
            var source = Path.Combine(workspace.FullName, "values.tsv");
            var parquet = Path.Combine(workspace.FullName, "values.parquet");
            await File.WriteAllTextAsync(source, $"Amount\n{input}\n-{input}\n", CancellationToken);

            var configuration = new DelimitedTextImportConfiguration(
                '\t', CsvFileEncoding.Utf8, true, '"', '"', false);
            var plan = new DelimitedTextImportPlan(configuration, [new("Amount", type)]);
            await importer.ConvertToParquetAsync(source, parquet, plan, "\n", 2, CancellationToken);

            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT typeof(Amount), Amount::VARCHAR FROM read_parquet($path) ORDER BY Amount";
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(parquet)));
            await using var reader = await command.ExecuteReaderAsync(CancellationToken);
            foreach (var expected in new[] { "-" + maximum, maximum })
            {
                Assert.True(await reader.ReadAsync(CancellationToken));
                Assert.Equal(type, reader.GetString(0));
                Assert.Equal(expected, reader.GetString(1));
            }

            Assert.False(await reader.ReadAsync(CancellationToken));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ImportAsync_ShouldConvertCsvToParquetAndReturnMetadata()
    {
        var importId = Guid.NewGuid();

        var sourceStorageKey =
            $"tests/duckdb/{importId:N}/source.csv";

        var resultStorageDirectory = $"tests/duckdb/{importId:N}/attempts";

        await using var scope =
            _fixture.Services.CreateAsyncScope();

        var fileStorage = scope.ServiceProvider
            .GetRequiredService<IFileStorage>();

        var importer = scope.ServiceProvider
            .GetRequiredService<DuckDbCsvImporter>();

        try
        {
            var csv = """
                Name,Amount,Country
                Alice,10,Poland
                Bob,20,Germany
                Charlie,30,Poland
                """;

            await using var sourceStream = new MemoryStream(
                Encoding.UTF8.GetBytes(csv)
            );

            await fileStorage.SaveAsync(
                sourceStorageKey,
                sourceStream,
                CancellationToken
            );

            var result = await importer.ImportAsync(
                sourceStorageKey,
                resultStorageDirectory,
                CsvTestData.Plan(3, new("Name", "VARCHAR"), new("Amount", "BIGINT"), new("Country", "VARCHAR")),
                CancellationToken
            );

            Assert.StartsWith(resultStorageDirectory + "/", result.StorageKey);
            Assert.EndsWith(".parquet", result.StorageKey);

            Assert.Equal(
                3,
                result.RowCount
            );

            Assert.Equal(
                3,
                result.ColumnCount
            );

            var resultExists = await fileStorage.ExistsAsync(
                result.StorageKey,
                CancellationToken
            );

            Assert.True(
                resultExists
            );

            await using var parquetStream =
                await fileStorage.OpenReadAsync(
                    result.StorageKey,
                    CancellationToken
                );

            var parquetMagic = new byte[4];

            await parquetStream.ReadExactlyAsync(
                parquetMagic,
                CancellationToken
            );

            Assert.Equal(
                "PAR1",
                Encoding.ASCII.GetString(parquetMagic)
            );
        }
        finally
        {
            await fileStorage.DeleteDirectoryAsync(
                $"tests/duckdb/{importId:N}",
                CancellationToken
            );
        }
    }
}
