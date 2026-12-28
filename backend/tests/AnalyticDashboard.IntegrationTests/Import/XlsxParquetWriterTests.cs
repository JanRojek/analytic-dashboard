using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;

using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using AnalyticDashboard.Infrastructure.Services.DuckDb;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxParquetWriterTests
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAsync_ShouldPreserveRowsTypesAndCorrections(bool longPath)
    {
        var workspace = Directory.CreateTempSubdirectory("xlsx-parquet-test-");

        try
        {
            var directory = longPath
                ? workspace.CreateSubdirectory(new string('a', 130)).CreateSubdirectory(new string('b', 130))
                : workspace;
            var source = Path.Combine(directory.FullName, "source.xlsx");
            var parquet = Path.Combine(directory.FullName, "result.parquet");

            CreateWorkbook(source, """
                <sheetData>
                    <row r="4">
                        <c r="B4" t="inlineStr"><is><t>Amount</t></is></c>
                        <c r="C4" t="inlineStr"><is><t>Note</t></is></c>
                        <c r="D4" t="inlineStr"><is><t>Flag</t></is></c>
                        <c r="E4" t="inlineStr"><is><t>Date</t></is></c>
                        <c r="F4" t="inlineStr"><is><t>Net</t></is></c>
                    </row>
                    <row r="5">
                        <c r="B5"><v>9007199254740993</v></c>
                        <c r="C5" t="inlineStr"><is><t xml:space="preserve">  a,&quot;b&quot;&#10;ż😀  </t></is></c>
                        <c r="D5" t="b"><v>1</v></c>
                        <c r="E5" t="d"><v>2024-01-02</v></c>
                        <c r="F5"><f>1.125+2</f><v>3.125</v></c>
                    </row>
                    <row r="7">
                        <c r="B7"><v>12.5</v></c>
                        <c r="C7" t="e"><v>#N/A</v></c>
                        <c r="D7" t="e"><v>#DIV/0!</v></c>
                        <c r="F7"><f>1+2</f></c>
                    </row>
                </sheetData>
                """);
            var original = File.ReadAllBytes(source);

            var plan = new XlsxImportPlan(
                new XlsxImportConfiguration("Sales", new XlsxCellRange(4, 9, 2, 6), true),
                [
                    new("Amount \"gross\"", "BIGINT"),
                    new("select", "VARCHAR"),
                    new("Flag", "BOOLEAN"),
                    new("Date", "DATE"),
                    new("Net", "DOUBLE")
                ],
                manualCorrections:
                [
                    new(9, 3, "=literal"),
                    new(7, 6, "1.5"),
                    new(7, 5, "2024-01-03"),
                    new(7, 4, null),
                    new(7, 3, ""),
                    new(7, 2, "12"),
                    new(6, 2, "7")
                ]
            );

            var validated = Validate(source, plan);
            var result = await CreateWriter().WriteAsync(source, parquet, validated, CancellationToken);
            Assert.Equal(5, result.RowCount);
            Assert.Equal(5, result.ColumnCount);
            Assert.Equal(original, File.ReadAllBytes(source));
            Assert.Empty(Directory.GetDirectories(directory.FullName));

            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """"
                SELECT "Amount ""gross""", "select", "Flag", CAST("Date" AS VARCHAR), "Net"
                FROM read_parquet($path);
                """";
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(parquet)));
            await using var reader = await command.ExecuteReaderAsync(CancellationToken);

            Assert.True(await reader.ReadAsync(CancellationToken));
            Assert.Equal(9007199254740993L, reader.GetInt64(0));
            Assert.Equal("  a,\"b\"\nż😀  ", reader.GetString(1));
            Assert.True(reader.GetBoolean(2));
            Assert.Equal("2024-01-02", reader.GetString(3));
            Assert.Equal(3.125d, reader.GetDouble(4));

            Assert.True(await reader.ReadAsync(CancellationToken));
            Assert.Equal(7L, reader.GetInt64(0));
            Assert.All(Enumerable.Range(1, 4), index => Assert.True(reader.IsDBNull(index)));

            Assert.True(await reader.ReadAsync(CancellationToken));
            Assert.Equal(12L, reader.GetInt64(0));
            Assert.Equal("", reader.GetString(1));
            Assert.True(reader.IsDBNull(2));
            Assert.Equal("2024-01-03", reader.GetString(3));
            Assert.Equal(1.5d, reader.GetDouble(4));

            Assert.True(await reader.ReadAsync(CancellationToken));
            Assert.All(Enumerable.Range(0, 5), index => Assert.True(reader.IsDBNull(index)));

            Assert.True(await reader.ReadAsync(CancellationToken));
            Assert.True(reader.IsDBNull(0));
            Assert.Equal("=literal", reader.GetString(1));
            Assert.All(Enumerable.Range(2, 3), index => Assert.True(reader.IsDBNull(index)));
            Assert.False(await reader.ReadAsync(CancellationToken));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("0.1", true)]
    [InlineData("0.10000000000000001", true)]
    [InlineData("0.100000001", false)]
    [InlineData("0.10000000149011612", true)]
    public async Task WriteAsync_ShouldCheckExcelSourceBeforeNarrowingToFloat(string value, bool accepted)
    {
        var workspace = Directory.CreateTempSubdirectory("xlsx-float-test-");

        try
        {
            var source = Path.Combine(workspace.FullName, "source.xlsx");
            var parquet = Path.Combine(workspace.FullName, "result.parquet");
            CreateWorkbook(source, $"""<sheetData><row r="1"><c r="A1"><v>{value}</v></c></row></sheetData>""");
            var plan = new XlsxImportPlan(
                new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 1, 1, 1), false),
                [new("sample_value", "FLOAT")]
            );

            if (!accepted)
            {
                var oldPlan = plan.WithValidation(1, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))));
                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    CreateWriter().WriteAsync(source, parquet, oldPlan, CancellationToken));
                Assert.False(File.Exists(parquet));
                return;
            }

            await CreateWriter().WriteAsync(source, parquet, Validate(source, plan), CancellationToken);
            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT sample_value FROM read_parquet($path)";
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(parquet)));
            Assert.Equal(0.1f, Assert.IsType<float>(await command.ExecuteScalarAsync(CancellationToken)));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("TINYINT", "-128", "CAST(sample_value AS VARCHAR)", "-128")]
    [InlineData("SMALLINT", "-32768", "CAST(sample_value AS VARCHAR)", "-32768")]
    [InlineData("INTEGER", "-2147483648", "CAST(sample_value AS VARCHAR)", "-2147483648")]
    [InlineData("BIGINT", "-9223372036854775808", "CAST(sample_value AS VARCHAR)", "-9223372036854775808")]
    [InlineData("UTINYINT", "255", "CAST(sample_value AS VARCHAR)", "255")]
    [InlineData("USMALLINT", "65535", "CAST(sample_value AS VARCHAR)", "65535")]
    [InlineData("UINTEGER", "4294967295", "CAST(sample_value AS VARCHAR)", "4294967295")]
    [InlineData("UBIGINT", "18446744073709551615", "CAST(sample_value AS VARCHAR)", "18446744073709551615")]
    [InlineData("FLOAT", "0.125", "CAST(sample_value AS VARCHAR)", "0.125")]
    [InlineData("DOUBLE", "9007199254740992", "CAST(CAST(sample_value AS BIGINT) AS VARCHAR)", "9007199254740992")]
    [InlineData("BOOLEAN", "true", "CAST(sample_value AS VARCHAR)", "true")]
    [InlineData("DATE", "1900-02-28", "CAST(sample_value AS VARCHAR)", "1900-02-28")]
    [InlineData("TIME", "23:59:59.999999", "CAST(sample_value AS VARCHAR)", "23:59:59.999999")]
    [InlineData("TIMESTAMP_S", "1970-01-01T00:00:01", "CAST(epoch_us(sample_value) AS VARCHAR)", "1000000")]
    [InlineData("TIMESTAMP_MS", "1970-01-01T00:00:01.123", "CAST(epoch_us(sample_value) AS VARCHAR)", "1123000")]
    [InlineData("TIMESTAMP", "1969-12-31T23:59:59.999999", "CAST(epoch_us(sample_value) AS VARCHAR)", "-1")]
    [InlineData("TIMESTAMP_NS", "1969-12-31T23:59:59.999999999", "CAST(epoch_ns(sample_value) AS VARCHAR)", "-1")]
    [InlineData("TIMESTAMP_NS", "1677-09-21T00:12:43.145224194", "CAST(epoch_ns(sample_value) AS VARCHAR)", "-9223372036854775806")]
    [InlineData("TIMESTAMP_NS", "2262-04-11T23:47:16.854775806", "CAST(epoch_ns(sample_value) AS VARCHAR)", "9223372036854775806")]
    [InlineData("TIMESTAMPTZ", "1970-01-01T05:30:01.123456+05:30", "CAST(epoch_us(sample_value) AS VARCHAR)", "1123456")]
    [InlineData("TIMESTAMP_NS", "1970-01-01T00:00:00.123456", "CAST(epoch_ns(sample_value) AS VARCHAR)", "123456000")]
    [InlineData("TIMESTAMPTZ", "1970-01-01T00:00:01.123456Z", "CAST(epoch_us(sample_value) AS VARCHAR)", "1123456")]
    [InlineData("TIMESTAMP WITH TIME ZONE", "1970-01-01T00:00:01.123456Z", "CAST(epoch_us(sample_value) AS VARCHAR)", "1123456")]
    [InlineData("VARCHAR", "340282366920938463463374607431768211455", "sample_value", "340282366920938463463374607431768211455")]
    public async Task WriteAsync_ShouldRoundTripSupportedTypes(
        string type,
        string value,
        string projection,
        string expected)
    {
        var workspace = Directory.CreateTempSubdirectory("xlsx-parquet-type-test-");

        try
        {
            var source = Path.Combine(workspace.FullName, "source.xlsx");
            var parquet = Path.Combine(workspace.FullName, "result.parquet");
            CreateWorkbook(source, "<sheetData/>");

            // The correction takes the same conversion path as a literal
            // source value, and exercises a physically absent cell.
            var plan = new XlsxImportPlan(
                new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 1, 1, 1), false),
                [new("sample_value", type)],
                manualCorrections: [new(1, 1, value)]
            );

            await CreateWriter().WriteAsync(source, parquet, Validate(source, plan), CancellationToken);

            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {projection} FROM read_parquet($path);";
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(parquet)));
            Assert.Equal(expected, Assert.IsType<string>(await command.ExecuteScalarAsync(CancellationToken)));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, "1900-01-01 12:00:00")]
    [InlineData(true, "1904-01-02 12:00:00")]
    public async Task WriteAsync_ShouldPreserveExcelDateSystemsAndDuration(bool uses1904, string expected)
    {
        var workspace = Directory.CreateTempSubdirectory("xlsx-parquet-date-test-");

        try
        {
            var source = Path.Combine(workspace.FullName, "source.xlsx");
            var parquet = Path.Combine(workspace.FullName, "result.parquet");
            CreateWorkbook(
                source,
                """
                <sheetData>
                    <row r="1">
                        <c r="A1" s="1"><v>1.5</v></c>
                        <c r="B1" s="2"><v>1.5</v></c>
                    </row>
                </sheetData>
                """,
                uses1904,
                new Stylesheet(new CellFormats(
                    new CellFormat { NumberFormatId = 0 },
                    new CellFormat { NumberFormatId = 22 },
                    new CellFormat { NumberFormatId = 46 }
                ))
            );

            var plan = new XlsxImportPlan(
                new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 1, 1, 2), false),
                [new("Moment", "TIMESTAMP"), new("Duration", "BIGINT")]
            );

            await CreateWriter().WriteAsync(source, parquet, Validate(source, plan), CancellationToken);

            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT CAST(Moment AS VARCHAR), Duration FROM read_parquet($path);";
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(parquet)));
            await using var reader = await command.ExecuteReaderAsync(CancellationToken);

            Assert.True(await reader.ReadAsync(CancellationToken));
            Assert.Equal(expected, reader.GetString(0));
            Assert.Equal(129600000000L, reader.GetInt64(1));
            Assert.False(await reader.ReadAsync(CancellationToken));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("FLOAT")]
    [InlineData("DOUBLE")]
    public async Task WriteAsync_ShouldPreserveSignedFloatingPointZero(string type)
    {
        var workspace = Directory.CreateTempSubdirectory("xlsx-parquet-zero-test-");

        try
        {
            var source = Path.Combine(workspace.FullName, "source.xlsx");
            var parquet = Path.Combine(workspace.FullName, "result.parquet");
            CreateWorkbook(source, "<sheetData/>");

            var plan = new XlsxImportPlan(
                new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 3, 1, 1), false),
                [new("Value", type)],
                manualCorrections: [new(1, 1, "-0"), new(2, 1, "0"), new(3, 1, "-0")]
            );

            await CreateWriter().WriteAsync(source, parquet, Validate(source, plan), CancellationToken);

            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT CAST(\"Value\" AS DOUBLE) FROM read_parquet($path);";
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(parquet)));
            await using var reader = await command.ExecuteReaderAsync(CancellationToken);

            foreach (var expected in new[] { long.MinValue, 0L, long.MinValue })
            {
                Assert.True(await reader.ReadAsync(CancellationToken));
                Assert.Equal(expected, BitConverter.DoubleToInt64Bits(reader.GetDouble(0)));
            }

            Assert.False(await reader.ReadAsync(CancellationToken));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WriteAsync_ShouldPreserveSparseRowsAcrossAppenderBatches()
    {
        var workspace = Directory.CreateTempSubdirectory("xlsx-parquet-batch-test-");

        try
        {
            var source = Path.Combine(workspace.FullName, "source.xlsx");
            var parquet = Path.Combine(workspace.FullName, "result.parquet");
            CreateWorkbook(source, "<sheetData/>");

            var plan = new XlsxImportPlan(
                new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 4097, 1, 1), false),
                [new("Id", "BIGINT")],
                manualCorrections: [new(1, 1, "1"), new(2049, 1, "2049"), new(4097, 1, "4097")]
            );

            await CreateWriter().WriteAsync(source, parquet, Validate(source, plan), CancellationToken);

            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT Id FROM read_parquet($path);";
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(parquet)));
            await using var reader = await command.ExecuteReaderAsync(CancellationToken);

            for (var index = 1; index <= 4097; index++)
            {
                Assert.True(await reader.ReadAsync(CancellationToken));

                if (index is 1 or 2049 or 4097)
                {
                    Assert.Equal(index, reader.GetInt64(0));
                }
                else
                {
                    Assert.True(reader.IsDBNull(0));
                }
            }

            Assert.False(await reader.ReadAsync(CancellationToken));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WriteAsync_ShouldPreserveSchemaWhenThereAreNoDataRows()
    {
        var workspace = Directory.CreateTempSubdirectory("xlsx-parquet-empty-test-");

        try
        {
            var source = Path.Combine(workspace.FullName, "source.xlsx");
            var parquet = Path.Combine(workspace.FullName, "result.parquet");
            CreateWorkbook(source, """
                <sheetData>
                    <row r="1">
                        <c r="A1" t="inlineStr"><is><t>Id</t></is></c>
                        <c r="B1" t="inlineStr"><is><t>Name</t></is></c>
                    </row>
                </sheetData>
                """);

            var plan = new XlsxImportPlan(
                new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 1, 1, 2), true),
                [new("Id", "BIGINT"), new("Name", "VARCHAR")]
            );

            var result = await CreateWriter().WriteAsync(source, parquet, Validate(source, plan), CancellationToken);
            Assert.Equal(0, result.RowCount);
            Assert.Equal(2, result.ColumnCount);
            Assert.True(File.Exists(parquet));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WriteAsync_ShouldRejectUnvalidatedChangedAndInvalidSourcesWithoutPublishingOutput()
    {
        var workspace = Directory.CreateTempSubdirectory("xlsx-parquet-rejected-test-");

        try
        {
            var source = Path.Combine(workspace.FullName, "source.xlsx");
            var parquet = Path.Combine(workspace.FullName, "result.parquet");
            CreateWorkbook(source, """<sheetData><row r="1"><c r="A1"><v>7</v></c></row></sheetData>""");

            var plan = new XlsxImportPlan(
                new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 1, 1, 1), false),
                [new("Id", "BIGINT")]
            );
            var writer = CreateWriter();

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                writer.WriteAsync(source, parquet, plan, CancellationToken));
            Assert.False(File.Exists(parquet));

            var validated = Validate(source, plan);

            File.Delete(source);
            CreateWorkbook(source, """<sheetData><row r="1"><c r="A1"><v>8</v></c></row></sheetData>""");
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                writer.WriteAsync(source, parquet, validated, CancellationToken));
            Assert.False(File.Exists(parquet));

            File.Delete(source);
            CreateWorkbook(source, """<sheetData><row r="1"><c r="A1"><v>8.5</v></c></row></sheetData>""");
            var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
            var invalid = plan.WithValidation(1, digest);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                writer.WriteAsync(source, parquet, invalid, CancellationToken));
            Assert.False(File.Exists(parquet));
            Assert.Empty(Directory.GetDirectories(workspace.FullName));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("HUGEINT")]
    [InlineData("UHUGEINT")]
    public async Task WriteAsync_ShouldReject128BitIntegerTypesInsteadOfLosingPrecision(string type)
    {
        var workspace = Directory.CreateTempSubdirectory("xlsx-parquet-hugeint-test-");

        try
        {
            var source = Path.Combine(workspace.FullName, "source.xlsx");
            var parquet = Path.Combine(workspace.FullName, "result.parquet");
            CreateWorkbook(source, "<sheetData/>");

            var plan = new XlsxImportPlan(
                new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 1, 1, 1), false),
                [new("Value", type)],
                validatedRowCount: 1,
                validatedSourceSha256: Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))),
                manualCorrections: [new(1, 1, "123456789012345678901234567890")]
            );

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                CreateWriter().WriteAsync(source, parquet, plan, CancellationToken));
            Assert.False(File.Exists(parquet));
            Assert.Empty(Directory.GetDirectories(workspace.FullName));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WriteAsync_ShouldNotOverwriteExistingDestinationOrIgnoreCancellation()
    {
        var workspace = Directory.CreateTempSubdirectory("xlsx-parquet-existing-test-");

        try
        {
            var source = Path.Combine(workspace.FullName, "source.xlsx");
            var parquet = Path.Combine(workspace.FullName, "result.parquet");
            CreateWorkbook(source, "<sheetData/>");

            var plan = Validate(source, new XlsxImportPlan(
                new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 1, 1, 1), false),
                [new("Value", "VARCHAR")]
            ));
            var writer = CreateWriter();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                writer.WriteAsync(source, parquet, plan, new CancellationToken(true)));
            Assert.False(File.Exists(parquet));

            File.WriteAllText(parquet, "existing");
            await Assert.ThrowsAsync<IOException>(() =>
                writer.WriteAsync(source, parquet, plan, CancellationToken));
            Assert.Equal("existing", File.ReadAllText(parquet));
            Assert.Empty(Directory.GetDirectories(workspace.FullName));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WriteAsync_ShouldPreserveValuesAcrossExtensionsAndMarkupCompatibility()
    {
        var workspace = Directory.CreateTempSubdirectory("xlsx-parquet-markup-");
        try
        {
            var source = Path.Combine(workspace.FullName, "source.xlsx");
            var parquet = Path.Combine(workspace.FullName, "result.parquet");
            CreateWorkbook(source, """
                <sheetData xmlns:x="urn:example"
                    xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                    mc:Ignorable="x">
                    <row>
                        <c><x:payload><v>99</v></x:payload><v>42</v></c>
                        <c t="inlineStr"><is><r/><x:payload><t>ignored</t></x:payload><t>valid</t></is></c>
                        <c>
                            <mc:AlternateContent>
                                <mc:Choice Requires="x"><v>99</v></mc:Choice>
                                <mc:Fallback><v>7</v></mc:Fallback>
                            </mc:AlternateContent>
                        </c>
                    </row>
                </sheetData>
                """);
            var plan = new XlsxImportPlan(
                new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 1, 1, 3), false),
                [new("Id", "INTEGER"), new("Note", "VARCHAR"), new("Count", "INTEGER")]);
            await CreateWriter().WriteAsync(source, parquet, Validate(source, plan), CancellationToken);

            await using var connection = new DuckDBConnection("DataSource=:memory:");
            await connection.OpenAsync(CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT Id, Note, Count FROM read_parquet($path)";
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(parquet)));
            await using var reader = await command.ExecuteReaderAsync(CancellationToken);
            Assert.True(await reader.ReadAsync(CancellationToken));
            Assert.Equal(42, reader.GetInt32(0));
            Assert.Equal("valid", reader.GetString(1));
            Assert.Equal(7, reader.GetInt32(2));
            Assert.False(await reader.ReadAsync(CancellationToken));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WriteAsync_ShouldRemoveWorkspaceWhenPackageExceedsLimit()
    {
        var workspace = Directory.CreateTempSubdirectory("xlsx-parquet-limit-");
        try
        {
            var source = Path.Combine(workspace.FullName, "source.xlsx");
            var output = Path.Combine(workspace.FullName, "result.parquet");
            using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
            {
                for (var index = 0; index <= 4096; index++)
                {
                    zip.CreateEntry(index.ToString());
                }
            }

            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
            var plan = new XlsxImportPlan(
                new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 1, 1, 1), false),
                [new("Value", "VARCHAR")]
            ).WithValidation(1, hash);

            await Assert.ThrowsAsync<ImportResourceLimitException>(() =>
                CreateWriter().WriteAsync(source, output, plan, CancellationToken));
            Assert.False(File.Exists(output));
            Assert.Empty(workspace.EnumerateDirectories());
            Assert.Single(workspace.EnumerateFiles());
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    private static XlsxParquetWriter CreateWriter()
    {
        return new XlsxParquetWriter(
            new XlsxWorkbookReader(),
            Options.Create(new ImportJobOptions()),
            NullLogger<XlsxParquetWriter>.Instance
        );
    }

    private static XlsxImportPlan Validate(string source, XlsxImportPlan plan)
    {
        var validator = new XlsxWorkbookValidator(
            new XlsxWorkbookReader(),
            NullLogger<XlsxWorkbookValidator>.Instance
        );

        var validation = validator.Validate(source, plan, CancellationToken);
        Assert.Equal(0L, validation.Diagnostics.IssueCount);
        Assert.NotNull(validation.SourceSha256);

        return plan.WithValidation(validation.Diagnostics.RowCount, validation.SourceSha256);
    }

    private static void CreateWorkbook(
        string path,
        string sheetData,
        bool uses1904 = false,
        Stylesheet? stylesheet = null)
    {
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new Workbook(new WorkbookProperties { Date1904 = uses1904 });

        if (stylesheet is not null)
        {
            var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
            stylesPart.Stylesheet = stylesheet;
            stylesPart.Stylesheet.Save();
        }

        var sheets = workbookPart.Workbook.AppendChild(new Sheets());
        var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();

        var xml = $"""
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                {sheetData}
            </worksheet>
            """;

        using var data = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        worksheetPart.FeedData(data);
        sheets.AppendChild(new Sheet
        {
            Id = workbookPart.GetIdOfPart(worksheetPart),
            Name = "Sales",
            SheetId = 1u
        });
        workbookPart.Workbook.Save();
    }
}
