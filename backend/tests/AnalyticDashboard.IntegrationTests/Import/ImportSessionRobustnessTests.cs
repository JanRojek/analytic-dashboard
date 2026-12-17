using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using DuckDB.NET.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.IntegrationTests.Import;

[Collection("CSV validation robustness")]
public sealed class ImportSessionRobustnessTests
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("quoted-empty")]
    [InlineData("multiline")]
    [InlineData("no-header")]
    [InlineData("no-quote")]
    [InlineData("tab")]
    [InlineData("unicode-bom")]
    [InlineData("repeated-header")]
    [InlineData("manual-middle")]
    public async Task ValidateAndImport_ShouldPreserveExactValues(string scenario)
    {
        var configuration = Configuration();
        var options = new CsvRepairOptions();
        var summary = new CsvRepairSummary(0, 0, 0, 0, 0, 0);
        CsvManualCorrection[] corrections = [];
        string source;
        string prepared;
        string?[][] rows;

        switch (scenario)
        {
            case "quoted-empty":
                source = "Id,Text,Amount\n1,\"\",\n2,,\"\"\n3, ,0";
                prepared = source;
                rows = [["1", "", null], ["2", null, ""], ["3", " ", "0"]];
                break;
            case "multiline":
                source = "Id,Text,Amount\r\n1,\"a\r\n\r\nb\",10\r\n\r\n2,\"He said \"\"Hi\"\"\",20,,\r\n";
                prepared = "Id,Text,Amount\r\n1,\"a\r\n\r\nb\",10\r\n2,\"He said \"\"Hi\"\"\",20\r\n";
                rows = [["1", "a\r\n\r\nb", "10"], ["2", "He said \"Hi\"", "20"]];
                options = new CsvRepairOptions(
                    TrimExtraEmptyTrailingFields: true,
                    SkipBlankRecords: true
                );
                summary = new CsvRepairSummary(0, 0, 1, 2, 1, 0);
                break;
            case "no-header":
                configuration = Configuration(hasHeader: false);
                source = "1,alpha\n2,beta,20,,\n3,gamma,30";
                prepared = "1,alpha,\n2,beta,20\n3,gamma,30";
                rows = [["1", "alpha", null], ["2", "beta", "20"], ["3", "gamma", "30"]];
                options = new CsvRepairOptions(
                    PadMissingTrailingFields: true,
                    TrimExtraEmptyTrailingFields: true
                );
                summary = new CsvRepairSummary(1, 1, 1, 2, 0, 0);
                break;
            case "no-quote":
                configuration = new DelimitedTextImportConfiguration(',', CsvFileEncoding.Utf8, true, null, null, false);
                source = "Id,Text,Amount\n1,a\"b\n2,c,20";
                prepared = "Id,Text,Amount\n1,a\"b,\n2,c,20";
                rows = [["1", "a\"b", null], ["2", "c", "20"]];
                options = new CsvRepairOptions(PadMissingTrailingFields: true);
                summary = new CsvRepairSummary(1, 1, 0, 0, 0, 0);
                break;
            case "tab":
                configuration = Configuration(delimiter: '\t');
                source = "Id\tText\tAmount\r\n1\t\"a\tb\"\t10\r\n2\tŁódź";
                prepared = source + "\t";
                rows = [["1", "a\tb", "10"], ["2", "Łódź", null]];
                options = new CsvRepairOptions(PadMissingTrailingFields: true);
                summary = new CsvRepairSummary(1, 1, 0, 0, 0, 0);
                break;
            case "unicode-bom":
                source = "\uFEFFId,Text,Amount\n1,😀\n2,東京,20,\n";
                prepared = "Id,Text,Amount\n1,😀,\n2,東京,20\n";
                rows = [["1", "😀", null], ["2", "東京", "20"]];
                options = new CsvRepairOptions(
                    PadMissingTrailingFields: true,
                    TrimExtraEmptyTrailingFields: true
                );
                summary = new CsvRepairSummary(1, 1, 1, 1, 0, 0);
                break;
            case "repeated-header":
                source = "Id,Text,Amount\n1,alpha,10\nId,Text,Amount\nId,Text,Other\n2,beta,20";
                prepared = "Id,Text,Amount\n1,alpha,10\nId,Text,Other\n2,beta,20";
                rows = [["1", "alpha", "10"], ["Id", "Text", "Other"], ["2", "beta", "20"]];
                options = new CsvRepairOptions(SkipRepeatedHeaders: true);
                summary = new CsvRepairSummary(0, 0, 0, 0, 0, 1);
                break;
            case "manual-middle":
                source = "Id,Text,Amount\n1,10\n2,a,b,20\n3,discard,30,extra\n4,keep,40";
                prepared = "Id,Text,Amount\n1,,10\n2,\"a,b\",20\n4,keep,40";
                rows = [["1", null, "10"], ["2", "a,b", "20"], ["4", "keep", "40"]];
                corrections =
                [
                    new(2, false, "1,,10"),
                    new(3, false, "2,\"a,b\",20"),
                    new(4, true, null)
                ];
                summary = new CsvRepairSummary(0, 0, 0, 0, 0, 0, 2, 1);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        var plan = new DelimitedTextImportPlan(
            configuration,
            Columns(),
            repairOptions: options,
            manualCorrections: corrections
        );

        await AssertImportAsync(source, prepared, plan, summary, rows);
    }

    [Theory]
    [InlineData("Id,Text,Amount\n1,a,10,extra", true, "ExtraFields")]
    [InlineData("Id,Text,Amount\n1,a,10,\"\"", true, "ExtraFields")]
    [InlineData("Id,Text,Amount\n1,a,10, ", true, "ExtraFields")]
    [InlineData("Id,Text\n1,a,10", true, "MissingFields")]
    [InlineData("Id,Text,Amount\n1,a\"b,10", true, "UnexpectedQuote")]
    [InlineData("Id,Text,Amount\n1,\"a,10\n2,b,20", true, "UnclosedQuote")]
    [InlineData("Id,Text,Amount\n1,\"a\"b,10", true, "UnexpectedCharacterAfterQuote")]
    [InlineData("", false, "NoRecords")]
    public async Task Validate_ShouldRejectUnsafeAutomaticRepairs(
        string source,
        bool hasHeader,
        string expectedIssue)
    {
        using var workspace = new TestStorage();
        await workspace.SaveSourceAsync(source);

        var plan = new DelimitedTextImportPlan(
            Configuration(hasHeader: hasHeader),
            Columns(),
            repairOptions: new CsvRepairOptions(true, true, true, hasHeader)
        );

        var exception = await Assert.ThrowsAsync<CsvStructuralValidationException>(() =>
            workspace.Validator.ValidateAsync(workspace.SourceKey, plan, CancellationToken)
        );

        Assert.Contains(exception.Diagnostics.Issues, issue => issue.Kind.ToString() == expectedIssue);
        Assert.False(Directory.Exists(workspace.ResultPath));
        await workspace.AssertSourceAsync(source);
    }

    [Fact]
    public async Task ValidateAndImport_ShouldReplayHundredsOfFragmentsAndOverAThousandRecordCorrections()
    {
        const int fragmentCount = 400;
        const int manualCount = 1200;
        var source = new StringBuilder("Id,Text,Amount\n");
        var prepared = new StringBuilder("Id,Text,Amount\n");
        var fragments = new List<CsvFragmentCorrection>();
        var manual = new List<CsvManualCorrection>();
        var rows = new List<string?[]>();

        for (var index = 1; index <= fragmentCount + manualCount; index++)
        {
            var id = index.ToString(CultureInfo.InvariantCulture);
            var corrected = $"{id},Paris,10";

            if (index <= fragmentCount)
            {
                source.Append(id).Append(",Pa");
                fragments.Add(new CsvFragmentCorrection(source.Length, "\"", ""));
                source.Append("\"ris,10\n");
            }
            else
            {
                source.Append(corrected).Append(",extra\n");
                manual.Add(new CsvManualCorrection(index + 1L, false, corrected));
            }

            prepared.Append(corrected).Append('\n');
            rows.Add([id, "Paris", "10"]);
        }

        var plan = new DelimitedTextImportPlan(
            Configuration(),
            Columns(),
            manualCorrections: manual,
            fragmentCorrections: fragments
        );

        var summary = new CsvRepairSummary(0, 0, 0, 0, 0, 0, manualCount, 0, fragmentCount);

        await AssertImportAsync(source.ToString(), prepared.ToString(), plan, summary, rows);
    }

    [Fact]
    public async Task ValidateAndImport_ShouldNotLimitAutomaticRepairsToTheDiagnosticSample()
    {
        const int recordCount = 12_000;
        var source = new StringBuilder("Id,Text,Amount\n");
        var prepared = new StringBuilder("Id,Text,Amount\n");
        var rows = new List<string?[]>();

        for (var index = 1; index <= recordCount; index++)
        {
            var id = index.ToString(CultureInfo.InvariantCulture);
            source.Append(id).Append(",Paris\n");
            prepared.Append(id).Append(",Paris,\n");
            rows.Add([id, "Paris", null]);
        }

        var plan = new DelimitedTextImportPlan(
            Configuration(),
            Columns(),
            repairOptions: new CsvRepairOptions(PadMissingTrailingFields: true)
        );

        await AssertImportAsync(
            source.ToString(),
            prepared.ToString(),
            plan,
            new CsvRepairSummary(recordCount, recordCount, 0, 0, 0, 0),
            rows
        );
    }

    [Fact]
    public async Task ValidateAndImport_ShouldPreserveSingleColumnValuesAfterRepair()
    {
        const string source = "Note\r\n\"first,\r\nsecond\"\n\r\nNote\r\"\"\r\nplain;tail";
        const string prepared = "Note\n\"first,\r\nsecond\"\n\"\"\nplain;tail";
        var plan = new DelimitedTextImportPlan(
            Configuration(delimiter: null), [new("Note", "VARCHAR")],
            repairOptions: new CsvRepairOptions(SkipBlankRecords: true, SkipRepeatedHeaders: true));

        await AssertImportAsync(source, prepared, plan, new CsvRepairSummary(0, 0, 0, 0, 1, 1),
            [["first,\r\nsecond"], [""], ["plain;tail"]]);
    }

    [Fact]
    public async Task ValidateAndImport_ShouldReportNativeByteLimitAfterFragmentRepair()
    {
        using var workspace = new TestStorage();
        const string header = "Id,Text,Amount\n";
        var value = new string('é', 999_998);
        var source = header + "1," + value + ",0\n";
        var plan = new DelimitedTextImportPlan(Configuration(), Columns());
        await workspace.SaveSourceAsync(source);
        var validation = await workspace.Validator.ValidateAsync(workspace.SourceKey, plan, CancellationToken);
        Assert.Equal(1, validation.RowCount);

        var repaired = plan.WithFragmentCorrections([new(header.Length + 2, "é", "éé")]);
        var error = await Assert.ThrowsAsync<CsvPreviewException>(() =>
            workspace.Validator.ValidateAsync(workspace.SourceKey, repaired, CancellationToken));
        Assert.Equal(CsvPreviewFailure.RecordTooLarge, error.Failure);
        Assert.DoesNotContain("é", error.Message, StringComparison.Ordinal);

        // Simulate an already approved plan with the right repair counts and content digest.
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(header + "1,é" + value + ",0\n")));
        var validated = repaired.WithValidation(1, new CsvRepairSummary(0, 0, 0, 0, 0, 0, FragmentCorrectionCount: 1), digest);
        var importer = (IImportExecutor)workspace.Importer;
        var execution = await Assert.ThrowsAsync<PermanentImportException>(() =>
            importer.ImportAsync(workspace.SourceKey, workspace.ResultDirectory, validated, CancellationToken));
        Assert.Equal("csv_record_too_large", execution.DiagnosticCode);
        Assert.Equal(error.Message, execution.Message);
        await workspace.AssertSourceAsync(source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Import_ShouldHonorDigestOfPreviouslyApprovedTerminators(bool changeValue)
    {
        using var workspace = new TestStorage();
        const string approved = "Id,Text,Amount\r\n1,keep,10\r";
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(approved)));
        var plan = new DelimitedTextImportPlan(
            Configuration(), Columns(), validatedRowCount: 1, validatedContentSha256: digest);
        await workspace.SaveSourceAsync(changeValue ? approved.Replace("keep", "edit", StringComparison.Ordinal) : approved);

        if (changeValue)
        {
            var failure = await Assert.ThrowsAsync<CsvPreviewException>(() =>
                workspace.Importer.ImportAsync(workspace.SourceKey, workspace.ResultDirectory, plan, CancellationToken));
            Assert.Contains("content no longer matches", failure.Message, StringComparison.Ordinal);
            return;
        }

        var import = await workspace.Importer.ImportAsync(workspace.SourceKey, workspace.ResultDirectory, plan, CancellationToken);
        Assert.Equal(1, import.RowCount);
        await workspace.Storage.ExecuteWithReadLeaseAsync(import.StorageKey, async (path, ct) =>
        {
            await using var connection = new DuckDBConnection("Data Source=:memory:");
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT Text FROM read_parquet($path)";
            command.Parameters.Add(new DuckDBParameter("path", path));
            Assert.Equal("keep", await command.ExecuteScalarAsync(ct));
            return true;
        }, CancellationToken);
    }

    private static async Task AssertImportAsync(
        string source,
        string prepared,
        DelimitedTextImportPlan plan,
        CsvRepairSummary summary,
        IReadOnlyList<string?[]> rows)
    {
        using var workspace = new TestStorage();
        await workspace.SaveSourceAsync(source);

        var validation = await workspace.Validator.ValidateAsync(
            workspace.SourceKey,
            plan,
            CancellationToken
        );

        Assert.Equal(rows.Count, validation.RowCount);
        Assert.Equal(summary, validation.RepairSummary);
        Assert.True(validation.Diagnostics.IsComplete);
        Assert.Equal(0L, validation.Diagnostics.UnresolvedIssueCount);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prepared))),
            validation.ContentSha256
        );

        var validated = plan.WithValidation(
            validation.RowCount,
            validation.RepairSummary,
            validation.ContentSha256
        );
        var imported = await workspace.Importer.ImportAsync(
            workspace.SourceKey,
            workspace.ResultDirectory,
            validated,
            CancellationToken
        );

        Assert.Equal(rows.Count, imported.RowCount);
        Assert.Equal(plan.Columns.Count, imported.ColumnCount);

        await workspace.Storage.ExecuteWithReadLeaseAsync(
            imported.StorageKey,
            async (path, ct) =>
            {
                await using var connection = new DuckDBConnection("DataSource=:memory:;threads=1");
                await connection.OpenAsync(ct);
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT * FROM read_parquet($path)";
                command.Parameters.Add(new DuckDBParameter("path", path));
                await using var reader = await command.ExecuteReaderAsync(ct);

                Assert.Equal(plan.Columns.Select(column => column.Name),
                    Enumerable.Range(0, reader.FieldCount).Select(reader.GetName));

                foreach (var row in rows)
                {
                    Assert.True(await reader.ReadAsync(ct));

                    for (var column = 0; column < row.Length; column++)
                    {
                        if (row[column] is null)
                        {
                            Assert.True(reader.IsDBNull(column));
                        }
                        else
                        {
                            Assert.Equal(row[column], reader.GetString(column));
                        }
                    }
                }

                Assert.False(await reader.ReadAsync(ct));
                return true;
            },
            CancellationToken
        );

        await workspace.AssertSourceAsync(source);
    }

    private static DelimitedTextImportConfiguration Configuration(char? delimiter = ',', bool hasHeader = true)
    {
        return new DelimitedTextImportConfiguration(delimiter, CsvFileEncoding.Utf8, hasHeader, '"', '"', false);
    }

    private static CsvImportColumn[] Columns()
    {
        return [new("Id", "VARCHAR"), new("Text", "VARCHAR"), new("Amount", "VARCHAR")];
    }

    private sealed class TestStorage : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("aperture-csv-robustness-");
        private readonly string _datasetDirectory = $"datasets/{Guid.NewGuid():N}";

        public TestStorage()
        {
            Storage = new LocalFileStorage(_root.FullName);
            Importer = new DuckDbCsvImporter(
                Storage,
                NullLogger<DuckDbCsvImporter>.Instance,
                Options.Create(new ImportJobOptions { DuckDbThreads = 1, DuckDbMemoryLimitMb = 512 }),
                TimeProvider.System
            );
            Validator = new DuckDbCsvImportValidator(
                Storage,
                Importer,
                NullLogger<DuckDbCsvImportValidator>.Instance
            );
        }

        public LocalFileStorage Storage { get; }
        public DuckDbCsvImporter Importer { get; }
        public DuckDbCsvImportValidator Validator { get; }
        public string SourceKey => _datasetDirectory + "/source.csv";
        public string ResultDirectory => _datasetDirectory + "/results";
        public string ResultPath => Path.Combine(_root.FullName, ResultDirectory);

        public async Task SaveSourceAsync(string source)
        {
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(source));
            await Storage.SaveAsync(SourceKey, stream, CancellationToken);
        }

        public async Task AssertSourceAsync(string source)
        {
            await using var stream = await Storage.OpenReadAsync(SourceKey, CancellationToken);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, CancellationToken);
            Assert.Equal(Encoding.UTF8.GetBytes(source), buffer.ToArray());
        }

        public void Dispose()
        {
            _root.Delete(recursive: true);
        }
    }
}
