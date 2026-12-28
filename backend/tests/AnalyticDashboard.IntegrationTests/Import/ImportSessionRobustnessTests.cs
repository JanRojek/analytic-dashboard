using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data.Serialization;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using AnalyticDashboard.Infrastructure.Services.DuckDb;
using DuckDB.NET.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.IntegrationTests.Import;

[Collection<ImportPreviewAndValidationCollection>]
public sealed class ImportSessionRobustnessTests
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(',', false)]
    [InlineData('\t', true)]
    public async Task ValidateAndImport_ShouldKeepFirstValueFeffAfterSkippingPreambleLines(
        char delimiter,
        bool repair)
    {
        var terminator = repair ? "\r" : "\n";
        var data = $"\uFEFFalpha{delimiter}bravo\ncharlie{delimiter}delta{terminator}";
        var source = (repair ? "\uFEFF" : "") + "Report\r\n" + data;
        var configuration = new DelimitedTextImportConfiguration(
            delimiter, CsvFileEncoding.Utf8, false, '"', '"', true, skipLeadingLines: 1);
        var plan = new DelimitedTextImportPlan(configuration, [new("First", "VARCHAR"), new("Second", "VARCHAR")]);
        if (repair)
        {
            plan = plan.WithFragmentCorrections([new(data.IndexOf("bravo", StringComparison.Ordinal), "bravo", "fixed")]);
        }

        var value = repair ? "fixed" : "bravo";
        await AssertImportAsync(
            source,
            $"\uFEFFalpha{delimiter}{value}\ncharlie{delimiter}delta\n",
            plan,
            new CsvRepairSummary(0, 0, 0, 0, 0, 0, FragmentCorrectionCount: repair ? 1 : 0),
            [["\uFEFFalpha", value], ["charlie", "delta"]],
            async workspace =>
            {
                var raw = await workspace.Preview.ReadRawAsync(
                    workspace.SourceKey, CsvFileEncoding.Utf8, 0, 1, CancellationToken);
                Assert.Equal(data, raw.Text);
                var preview = await workspace.Preview.ReadAsync(
                    workspace.SourceKey, configuration, null, CancellationToken);
                Assert.Equal(new[] { "\uFEFFalpha", "bravo" }, preview.Rows[0]);
                Assert.Equal(new[] { "charlie", "delta" }, preview.Rows[1]);
            }
        );
    }

    [Theory]
    [InlineData(',', "\n", "\n")]
    [InlineData('\t', "\r\n", "\r\n")]
    [InlineData(',', "\r", "\r")]
    [InlineData('\t', "\n", "\r\n")]
    public async Task PreviewValidationAndImport_ShouldAgreeOnTerminatorsOutsideQuotedValues(
        char delimiter,
        string first,
        string second)
    {
        var record1 = $"001{delimiter}\"start\r\nx\"{delimiter}25";
        var record2 = $"002{delimiter}\"next\ny\"{delimiter}43";
        var record3 = $"003{delimiter}tail{delimiter}12";
        var source = record1 + first + record2 + second + record3;
        var prepared = first == second && first != "\r\n" ? source : string.Join("\n", record1, record2, record3);
        var configuration = new DelimitedTextImportConfiguration(
            delimiter, CsvFileEncoding.Utf8, false, '"', '"', true);
        var plan = new DelimitedTextImportPlan(configuration, Columns());
        string?[][] rows = [["001", "start\r\nx", "25"], ["002", "next\ny", "43"], ["003", "tail", "12"]];

        await AssertImportAsync(source, prepared, plan, new CsvRepairSummary(0, 0, 0, 0, 0, 0), rows,
            async workspace =>
            {
                foreach (var settings in new[] { null, configuration })
                {
                    var preview = await workspace.Preview.ReadAsync(workspace.SourceKey, settings, null, CancellationToken);
                    Assert.False(preview.Configuration.HasHeader);
                    Assert.Equal(delimiter, preview.Configuration.Delimiter);
                    Assert.Equal(rows.Length, preview.Rows.Count);
                    for (var index = 0; index < rows.Length; index++)
                    {
                        Assert.Equal(rows[index], preview.Rows[index]);
                    }
                }
            }
        );
    }

    [Theory]
    [InlineData(',', "\n")]
    [InlineData('\t', "\r\n")]
    public async Task LeadingBlankRecord_ShouldRequireExplicitSkipBeforeReadingHeader(char delimiter, string newline)
    {
        var data = $"Id{delimiter}Note{newline}1{delimiter}ok{newline}2{delimiter}plain{newline}";
        var unskipped = Configuration(delimiter);
        var configuration = new DelimitedTextImportConfiguration(
            delimiter, CsvFileEncoding.Utf8, true, '"', '"', true, skipLeadingLines: 1);
        var plan = new DelimitedTextImportPlan(configuration, [new("Id", "VARCHAR"), new("Note", "VARCHAR")]);

        await AssertImportAsync(
            newline + data, $"Id{delimiter}Note\n1{delimiter}ok\n2{delimiter}plain\n",
            plan, new CsvRepairSummary(0, 0, 0, 0, 0, 0), [["1", "ok"], ["2", "plain"]],
            async workspace =>
            {
                foreach (var settings in new[] { null, unskipped })
                {
                    var error = await Assert.ThrowsAsync<CsvPreviewException>(() =>
                        workspace.Preview.ReadAsync(workspace.SourceKey, settings, null, CancellationToken));
                    Assert.Equal(CsvPreviewFailure.InvalidCsv, error.Failure);
                    Assert.Equal(CsvStructuralIssue.BlankHeaderMessage, error.Message);
                }

                var manual = await workspace.Preview.ReadAsync(
                    workspace.SourceKey, unskipped, ["Id", "Note"], CancellationToken);
                Assert.True(manual.IsSchemaOnly);
                Assert.Empty(manual.Rows);

                var unskippedPlan = new DelimitedTextImportPlan(unskipped, plan.Columns);
                var rejected = await Assert.ThrowsAsync<CsvStructuralValidationException>(() =>
                    workspace.Validator.ValidateAsync(workspace.SourceKey, unskippedPlan, CancellationToken));
                Assert.Contains(rejected.Diagnostics.Issues,
                    issue => issue is { Kind: CsvStructuralIssueKind.BlankRecord, IsHeader: true, RecordNumber: 1 });

                var repaired = await workspace.Validator.ValidateAsync(
                    workspace.SourceKey, unskippedPlan.WithFragmentCorrections([new(0, newline, "")]), CancellationToken);
                Assert.Equal(2, repaired.RowCount);

                var preview = await workspace.Preview.ReadAsync(
                    workspace.SourceKey, configuration, null, CancellationToken);
                Assert.Equal(new[] { "Id", "Note" }, preview.Columns.Select(column => column.Name));
                Assert.Equal(2, preview.Rows.Count);
                Assert.Equal(new[] { "1", "ok" }, preview.Rows[0]);
                Assert.Equal(new[] { "2", "plain" }, preview.Rows[1]);
            }
        );
    }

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
                prepared = "Id,Text,Amount\n1,\"a\r\n\r\nb\",10\n2,\"He said \"\"Hi\"\"\",20\n";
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
                prepared = "Id\tText\tAmount\n1\t\"a\tb\"\t10\n2\tŁódź\t";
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
    public void Repair_ShouldReportOutputLimitSeparatelyFromMalformedData()
    {
        const long limit = 4L * 1024 * 1024 * 1024;
        CsvRepairProcessor.CheckSize(limit, "CSV/TSV record repair");
        var error = Assert.Throws<CsvPreviewException>(() =>
            CsvRepairProcessor.CheckSize(limit + 1, "CSV/TSV fragment repair"));
        Assert.Equal(CsvPreviewFailure.ResourceLimitExceeded, error.Failure);
        Assert.Contains("fragment repair", error.Message);
        Assert.Contains((limit + 1).ToString("N0"), error.Message);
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
    [InlineData(false, "\r")]
    [InlineData(true, "\r")]
    [InlineData(false, "\r\n")]
    public async Task Import_ShouldHonorDigestOfPreviouslyApprovedTerminators(bool changeValue, string finalTerminator)
    {
        using var workspace = new TestStorage();
        var approved = "Id,Text,Amount\r\n1,keep,10" + finalTerminator;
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
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(path)));
            Assert.Equal("keep", await command.ExecuteScalarAsync(ct));
            return true;
        }, CancellationToken);
    }

    [Fact]
    public async Task Import_ShouldKeepPreviouslyApprovedFragmentOffsets()
    {
        using var workspace = new TestStorage();
        await workspace.SaveSourceAsync("Report\n\uFEFFalpha,bravo\ncharlie,delta\n");
        var configuration = new DelimitedTextImportConfiguration(
            ',', CsvFileEncoding.Utf8, false, '"', '"', true, skipLeadingLines: 1);
        var approved = "alpha,fixed\ncharlie,delta\n";
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(approved)));
        var legacyPlan = new DelimitedTextImportPlan(
            configuration,
            [new("First", "VARCHAR"), new("Second", "VARCHAR")],
            validatedRowCount: 2,
            repairSummary: new CsvRepairSummary(0, 0, 0, 0, 0, 0, FragmentCorrectionCount: 1),
            validatedContentSha256: digest,
            fragmentCorrections: [new("alpha,".Length, "bravo", "fixed")]
        );

        var imported = await workspace.Importer.ImportAsync(
            workspace.SourceKey, workspace.ResultDirectory, legacyPlan, CancellationToken);

        await workspace.Storage.ExecuteWithReadLeaseAsync(imported.StorageKey, async (path, ct) =>
        {
            await using var connection = new DuckDBConnection("Data Source=:memory:");
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = """SELECT "First" FROM read_parquet($path) WHERE "Second" = 'fixed'""";
            command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(path)));
            Assert.Equal("alpha", await command.ExecuteScalarAsync(ct));
            return true;
        }, CancellationToken);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Preview_ShouldHandleSplitUtf8AndInvalidSuffix(int remaining)
    {
        var prefix = "Id,Text\n1," + new string('a', 65536 - 10 - remaining);
        using var valid = new TestStorage();
        await valid.SaveSourceAsync(prefix + "😀\n2,é\n");
        var preview = await valid.Preview.ReadAsync(valid.SourceKey, null, null, CancellationToken);
        Assert.Equal(CsvFileEncoding.Utf8, preview.Configuration.Encoding);
        Assert.Equal("é", preview.Rows[1][1]);

        using var invalid = new TestStorage();
        var bytes = Encoding.UTF8.GetBytes(prefix).Concat(new byte[] { 0xF0, 0x9F, 0x98 }).ToArray();
        await invalid.Storage.SaveAsync(invalid.SourceKey, new MemoryStream(bytes), CancellationToken);
        var failure = await Assert.ThrowsAsync<CsvPreviewException>(() =>
            invalid.Preview.ReadAsync(invalid.SourceKey, null, null, CancellationToken, CsvFileEncoding.Utf8));
        Assert.Contains($"byte {prefix.Length + 1}", failure.Message);
    }

    [Fact]
    public async Task Preview_ShouldHonorBomAndRejectInvalidDataBeyondSample()
    {
        using var workspace = new TestStorage();
        var source = "\uFEFFId,Text\n" + string.Concat(Enumerable.Repeat("1,abc\n", 12000));
        var bytes = Encoding.UTF8.GetBytes(source).Append((byte)0xF1).ToArray();
        await workspace.Storage.SaveAsync(workspace.SourceKey, new MemoryStream(bytes), CancellationToken);
        var failure = await Assert.ThrowsAsync<CsvPreviewException>(() =>
            workspace.Preview.ReadAsync(workspace.SourceKey, null, null, CancellationToken));
        Assert.Equal(CsvPreviewFailure.InvalidCsv, failure.Failure);
        Assert.Contains($"byte {bytes.Length}", failure.Message);
        var plan = new DelimitedTextImportPlan(Configuration(), [new("Id", "VARCHAR"), new("Text", "VARCHAR")]);
        var validation = await Assert.ThrowsAsync<CsvPreviewException>(() =>
            workspace.Validator.ValidateAsync(workspace.SourceKey, plan, CancellationToken));
        Assert.Contains($"byte {bytes.Length}", validation.Message);
        var mismatch = await Assert.ThrowsAsync<CsvPreviewException>(() =>
            workspace.Preview.ReadRawAsync(workspace.SourceKey, CsvFileEncoding.Windows1252, 0, 0, CancellationToken));
        Assert.Equal(CsvPreviewFailure.UnsupportedEncoding, mismatch.Failure);
    }

    [Theory]
    [InlineData(',', CsvFileEncoding.Utf8)]
    [InlineData('\t', CsvFileEncoding.Utf16Le)]
    [InlineData(',', CsvFileEncoding.Utf16Be)]
    public async Task PreviewAndImport_ShouldKeepUnicodeAndUseUtf16FragmentOffsets(
        char delimiter, CsvFileEncoding encoding)
    {
        var source = $"Id{delimiter}Text{delimiter}Amount\n1{delimiter}\"España😀foo\"{delimiter}7\n"
            + $"2{delimiter}\"bar\"{delimiter}8\n";
        var prepared = source.Replace("foo", "Jalapeño", StringComparison.Ordinal);
        var plan = new DelimitedTextImportPlan(
            new(delimiter, encoding, true, '"', '"', false),
            Columns(),
            fragmentCorrections: [new(source.IndexOf("foo", StringComparison.Ordinal), "foo", "Jalapeño")]);
        await AssertImportAsync(source, prepared, plan, new CsvRepairSummary(0, 0, 0, 0, 0, 0, FragmentCorrectionCount: 1),
            [["1", "España😀Jalapeño", "7"], ["2", "bar", "8"]],
            async workspace =>
            {
                var preview = await workspace.Preview.ReadAsync(workspace.SourceKey, null, null, CancellationToken);
                Assert.Equal(encoding, preview.Configuration.Encoding);
                Assert.Equal("España😀foo", preview.Rows[0][1]);
                var offset = source.IndexOf("foo", StringComparison.Ordinal);
                var raw = await workspace.Preview.ReadRawAsync(workspace.SourceKey, encoding, offset, 0, CancellationToken);
                Assert.Equal(source[offset..], raw.Text);
                await Assert.ThrowsAsync<CsvPreviewException>(() =>
                    workspace.Preview.ReadRawAsync(workspace.SourceKey, encoding, offset - 1, 0, CancellationToken));
            });
    }

    [Theory]
    [InlineData(',', "1,\"foo\"\n2,\"bar\"\n")]
    [InlineData('\t', "1\t\"foo\"\n2\t\"bar\"\n")]
    public async Task Preview_ShouldPreferCompleteStandardQuotedFields(char delimiter, string records)
    {
        using var workspace = new TestStorage(delimiter);
        await workspace.SaveSourceAsync($"id{delimiter}name\n" + records);
        var preview = await workspace.Preview.ReadAsync(workspace.SourceKey, null, null, CancellationToken);
        Assert.Equal(delimiter, preview.Configuration.Delimiter);
        Assert.Equal('"', preview.Configuration.Quote);
        Assert.Equal("foo", preview.Rows[0][1]);
        Assert.Equal("bar", preview.Rows[1][1]);
    }

    [Fact]
    public async Task Preview_ShouldVerifyLateStandardQuotesAndDoubledQuotes()
    {
        using var workspace = new TestStorage();
        var source = "Id,Text\n" + string.Concat(Enumerable.Repeat("1,regular\n", 4000))
            + "2,\"one,two\"\n3,\"a\"\"b\"\n";
        await workspace.SaveSourceAsync(source);
        var preview = await workspace.Preview.ReadAsync(workspace.SourceKey, null, null, CancellationToken);
        Assert.Equal('"', preview.Configuration.Quote);
        Assert.Equal('"', preview.Configuration.Escape);
        Assert.Equal("regular", preview.Rows[0][1]);
    }

    [Theory]
    [InlineData(',', 0, false)]
    [InlineData('\t', 0, true)]
    [InlineData(',', 65535, false)]
    [InlineData('\t', 65535, true)]
    [InlineData(',', 131072, true)]
    public async Task Preview_ShouldRequireExplicitChoiceWhenCodePagesAgreeOnMixedBytes(
        char delimiter, int offset, bool invalidFirst)
    {
        using var workspace = new TestStorage(delimiter);
        var header = $"Id{delimiter}Text\n1{delimiter}";
        var prefix = header + new string('a', Math.Max(0, offset - header.Length));
        byte[] mixed = invalidFirst ? [0xE9, 0xC2, 0xA9] : [0xC2, 0xA9, 0xE9];
        byte[] bytes = [.. Encoding.UTF8.GetBytes(prefix), .. mixed, (byte)'\n'];
        await workspace.Storage.SaveAsync(workspace.SourceKey, new MemoryStream(bytes), CancellationToken);

        var preview = await Assert.ThrowsAsync<CsvPreviewException>(() =>
            workspace.Preview.ReadAsync(workspace.SourceKey, null, null, CancellationToken));
        Assert.Equal(CsvPreviewFailure.AmbiguousEncoding, preview.Failure);
        Assert.Contains("mixed encodings", preview.Message);
        Assert.Contains($"byte {prefix.Length + (invalidFirst ? 2 : 1)}", preview.Message);
        Assert.Contains("Â©", Assert.Single(preview.Alternatives!).Text);

        var raw = await Assert.ThrowsAsync<CsvPreviewException>(() =>
            workspace.Preview.ReadRawAsync(workspace.SourceKey, null, 0, 0, CancellationToken));
        Assert.Equal(preview.Failure, raw.Failure);
        var explicitUtf8 = await Assert.ThrowsAsync<CsvPreviewException>(() =>
            workspace.Preview.ReadRawAsync(workspace.SourceKey, CsvFileEncoding.Utf8, 0, 0, CancellationToken));
        Assert.Contains($"byte {prefix.Length + (invalidFirst ? 1 : 3)}", explicitUtf8.Message);
    }

    [Theory]
    [InlineData(',', CsvFileEncoding.Windows1250, "Łódź")]
    [InlineData('\t', CsvFileEncoding.Windows1252, "España")]
    [InlineData(',', CsvFileEncoding.Windows1250, "café")]
    [InlineData('\t', CsvFileEncoding.Windows1252, "café")]
    public async Task SingleCodePage_ShouldPreserveSelectedTextInParquet(
        char delimiter, CsvFileEncoding encoding, string value)
    {
        var source = $"Id{delimiter}Text{delimiter}Amount\n1{delimiter}{value}{delimiter}7\n";
        var plan = new DelimitedTextImportPlan(
            new(delimiter, encoding, true, '"', '"', false), Columns());
        await AssertImportAsync(source, source, plan, new CsvRepairSummary(0, 0, 0, 0, 0, 0),
            [["1", value, "7"]], async workspace =>
            {
                if (value == "café")
                {
                    var inferred = await workspace.Preview.ReadAsync(workspace.SourceKey, null, null, CancellationToken);
                    Assert.Equal(value, inferred.Rows[0][1]);
                }
                else
                {
                    var ambiguous = await Assert.ThrowsAsync<CsvPreviewException>(() =>
                        workspace.Preview.ReadAsync(workspace.SourceKey, null, null, CancellationToken));
                    Assert.Equal(CsvPreviewFailure.AmbiguousEncoding, ambiguous.Failure);
                }

                var preview = await workspace.Preview.ReadAsync(
                    workspace.SourceKey, null, null, CancellationToken, encoding);
                Assert.False(preview.EncodingWasInferred);
                Assert.Equal(value, preview.Rows[0][1]);
            });
    }

    [Theory]
    [InlineData(',')]
    [InlineData('\t')]
    public async Task Preview_ShouldDetectCodePageDifferencesAfterMixedEncodingEvidence(
        char delimiter)
    {
        using var workspace = new TestStorage(delimiter);

        var header = $"Id{delimiter}Text\n1{delimiter}";
        var padding = new string('a', 128 * 1024);

        byte[] bytes =
        [
            .. Encoding.UTF8.GetBytes(header),
            0xC2, 0xA9, 0xE9,
            .. Encoding.UTF8.GetBytes(padding),
            0xA3,
            (byte)'\n'
        ];

        await workspace.Storage.SaveAsync(
            workspace.SourceKey,
            new MemoryStream(bytes),
            CancellationToken
        );

        var preview = await Assert.ThrowsAsync<CsvPreviewException>(() =>
            workspace.Preview.ReadAsync(
                workspace.SourceKey, null, null, CancellationToken
            ));

        Assert.Equal(CsvPreviewFailure.AmbiguousEncoding, preview.Failure);
        Assert.Contains($"byte {header.Length + 3}", preview.Message);

        Assert.Collection(
            preview.Alternatives!,
            alternative => Assert.Contains("Ł", alternative.Text),
            alternative => Assert.Contains("£", alternative.Text)
        );

        var raw = await Assert.ThrowsAsync<CsvPreviewException>(() =>
            workspace.Preview.ReadRawAsync(
                workspace.SourceKey, null, 0, 0, CancellationToken
            ));

        Assert.Equal(preview.Failure, raw.Failure);

        Assert.Collection(
            raw.Alternatives!,
            alternative => Assert.Contains("Ł", alternative.Text),
            alternative => Assert.Contains("£", alternative.Text)
        );
    }

    private static async Task AssertImportAsync(
        string source,
        string prepared,
        DelimitedTextImportPlan plan,
        CsvRepairSummary summary,
        IReadOnlyList<string?[]> rows,
        Func<TestStorage, Task>? checkPreview = null)
    {
        using var workspace = new TestStorage(plan.Configuration.Delimiter);
        await workspace.SaveSourceAsync(source, plan.Configuration.Encoding);
        if (checkPreview is not null)
        {
            await checkPreview(workspace);
        }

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
        var persisted = Assert.IsType<DelimitedTextImportPlan>(
            ImportJsonSerializer.DeserializePlan(ImportJsonSerializer.SerializePlan(validated)));
        var imported = await workspace.Importer.ImportAsync(
            workspace.SourceKey,
            workspace.ResultDirectory,
            persisted,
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
                command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(path)));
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

        await workspace.AssertSourceAsync(source, plan.Configuration.Encoding);
    }

    private static DelimitedTextImportConfiguration Configuration(char? delimiter = ',', bool hasHeader = true)
    {
        return new DelimitedTextImportConfiguration(delimiter, CsvFileEncoding.Utf8, hasHeader, '"', '"', false);
    }

    private static ImportColumnDefinition[] Columns()
    {
        return [new("Id", "VARCHAR"), new("Text", "VARCHAR"), new("Amount", "VARCHAR")];
    }

    private sealed class TestStorage : IDisposable
    {
        private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("aperture-csv-robustness-");
        private readonly string _datasetDirectory = $"datasets/{Guid.NewGuid():N}";

        public TestStorage(char? delimiter = ',')
        {
            SourceKey = _datasetDirectory + (delimiter == '\t' ? "/source.tsv" : "/source.csv");
            Storage = new LocalFileStorage(_root.FullName);
            var options = Options.Create(new ImportJobOptions { DuckDbThreads = 1, DuckDbMemoryLimitMb = 512 });
            Importer = new DuckDbCsvImporter(
                Storage,
                NullLogger<DuckDbCsvImporter>.Instance,
                options,
                TimeProvider.System
            );
            Validator = new DuckDbCsvImportValidator(
                Storage,
                Importer,
                NullLogger<DuckDbCsvImportValidator>.Instance,
                _services.GetRequiredService<IServiceScopeFactory>()
            );
            Preview = new DuckDbCsvPreviewReader(Storage, options, NullLogger<DuckDbCsvPreviewReader>.Instance);
        }

        public LocalFileStorage Storage { get; }
        public DuckDbCsvImporter Importer { get; }
        public DuckDbCsvImportValidator Validator { get; }
        public DuckDbCsvPreviewReader Preview { get; }
        public string SourceKey { get; }
        public string ResultDirectory => _datasetDirectory + "/results";
        public string ResultPath => Path.Combine(_root.FullName, ResultDirectory);

        private static Encoding SourceEncoding(CsvFileEncoding encoding) => encoding switch
        {
            CsvFileEncoding.Utf16Le => Encoding.Unicode,
            CsvFileEncoding.Utf16Be => Encoding.BigEndianUnicode,
            CsvFileEncoding.Windows1250 => CodePagesEncodingProvider.Instance.GetEncoding(1250)!,
            CsvFileEncoding.Windows1252 => CodePagesEncodingProvider.Instance.GetEncoding(1252)!,
            _ => Encoding.UTF8
        };

        public async Task SaveSourceAsync(string source, CsvFileEncoding encoding = CsvFileEncoding.Utf8)
        {
            await using var stream = new MemoryStream(SourceEncoding(encoding).GetBytes(source));
            await Storage.SaveAsync(SourceKey, stream, CancellationToken);
        }

        public async Task AssertSourceAsync(string source, CsvFileEncoding encoding = CsvFileEncoding.Utf8)
        {
            await using var stream = await Storage.OpenReadAsync(SourceKey, CancellationToken);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, CancellationToken);
            Assert.Equal(SourceEncoding(encoding).GetBytes(source), buffer.ToArray());
        }

        public void Dispose()
        {
            _services.Dispose();
            _root.Delete(recursive: true);
        }
    }
}
