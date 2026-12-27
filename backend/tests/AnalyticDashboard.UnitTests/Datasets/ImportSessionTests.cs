using System.Text.Json;

using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.UnitTests.Datasets;

public sealed class ImportSessionTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private static ImportSession CreateSession() => new(
        Guid.NewGuid(),
        ImportSourceFormat.Csv,
        "sales.csv",
        1024L * 1024 * 1024,
        Now,
        TimeSpan.FromHours(24)
    );

    private static DelimitedTextImportConfiguration CreateConfiguration(char delimiter = ',') => new(
        delimiter, CsvFileEncoding.Utf8, true, '"', '"', false
    );

    [Fact]
    public void Constructor_ShouldReserveIdentifiersAndUseFinalStorageKey()
    {
        var session = CreateSession();

        Assert.NotEqual(Guid.Empty, session.Id);
        Assert.NotEqual(Guid.Empty, session.DatasetId);
        Assert.NotEqual(Guid.Empty, session.DatasetVersionId);
        Assert.Equal(ImportSourceFormat.Csv, session.SourceFormat);
        Assert.Equal(ImportSessionStatus.Uploading, session.Status);
        Assert.Equal(0L, session.Revision);
        Assert.Equal(Now.AddHours(24), session.ExpiresAtUtc);
        Assert.Equal(1024L * 1024 * 1024, session.FileSizeBytes);
        Assert.Equal($"datasets/{session.DatasetId:N}/imports/{session.DatasetVersionId:N}/source.csv", session.SourceStorageKey);
        Assert.Null(session.Configuration);
        Assert.Null(session.ConfirmedImportJobId);

        var dataset = new Dataset(session.DatasetId, session.OwnerId, "Sales");
        var version = new DatasetVersion(session.DatasetVersionId, dataset.Id, 1, ImportSourceFormat.Csv, session.OriginalFileName);

        Assert.Equal(session.DatasetId, dataset.Id);
        Assert.Equal(session.DatasetVersionId, version.Id);
        Assert.Null(dataset.CurrentVersionId);
        Assert.Equal(DatasetVersionStatus.Pending, version.Status);
    }

    [Fact]
    public void SetConfiguration_ShouldRequireReadyAndAdvanceRevision()
    {
        var session = CreateSession();
        var configuration = CreateConfiguration();

        Assert.Throws<InvalidOperationException>(() => session.SetConfiguration(configuration, Now));
        session.MarkReady(Now);
        Assert.Equal(1L, session.Revision);
        Assert.Equal(ImportSessionStatus.Ready, session.Status);
        Assert.Throws<InvalidOperationException>(() => session.MarkReady(Now));

        session.SetConfiguration(configuration, Now);
        Assert.Equal(2L, session.Revision);
        Assert.Equal(configuration, session.Configuration);

        var changed = CreateConfiguration(';');
        session.SetConfiguration(changed, Now);
        Assert.Equal(3L, session.Revision);
        Assert.Equal(changed, session.Configuration);
        Assert.Equal(ImportSourceFormat.Csv, session.SourceFormat);
    }

    [Fact]
    public void ExpiredSession_ShouldRejectStateChangesAtExpiry()
    {
        var session = CreateSession();
        var expiresAt = session.ExpiresAtUtc;

        Assert.False(session.IsExpired(expiresAt.AddTicks(-1)));
        Assert.True(session.IsExpired(expiresAt));
        Assert.Throws<InvalidOperationException>(() => session.MarkReady(expiresAt));

        session.MarkReady(expiresAt.AddTicks(-1));
        Assert.Throws<InvalidOperationException>(() => session.SetConfiguration(CreateConfiguration(), expiresAt));
        Assert.Equal(1L, session.Revision);
        Assert.Null(session.Configuration);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void Constructor_ShouldRejectNonPositiveFileSize(long bytes)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImportSession(
            Guid.NewGuid(),
            ImportSourceFormat.Csv,
            "sales.csv",
            bytes,
            Now,
            TimeSpan.FromHours(24)
        ));
    }

    [Theory]
    [InlineData("")]
    [InlineData("sales.xlsx")]
    [InlineData("../sales.csv")]
    [InlineData("dir\\sales.csv")]
    public void Constructor_ShouldRejectInvalidOriginalFileName(string name)
    {
        Assert.Throws<ArgumentException>(() => new ImportSession(
            Guid.NewGuid(),
            ImportSourceFormat.Csv,
            name,
            1L,
            Now,
            TimeSpan.FromHours(24)
        ));
    }

    [Fact]
    public void LegacyConfigurationJson_ShouldDefaultToNoSkippedLines()
    {
        const string json = """
            {
                "Delimiter": ",",
                "Encoding": 0,
                "HasHeader": true,
                "Quote": null,
                "Escape": null,
                "ImportAllColumnsAsText": false
            }
            """;

        var configuration = JsonSerializer.Deserialize<DelimitedTextImportConfiguration>(json);

        Assert.NotNull(configuration);
        Assert.Equal(0, configuration.SkipLeadingLines);
        Assert.Equal(CsvFileEncoding.Utf8, configuration.Encoding);
    }

    [Fact]
    public void LegacyPlanJson_ShouldPreserveStrictValidationAndNewPlansShouldRoundTrip()
    {
        const string json = """
            {
                "Configuration": {
                    "Delimiter": ",",
                    "Encoding": 0,
                    "HasHeader": true,
                    "Quote": null,
                    "Escape": null,
                    "ImportAllColumnsAsText": false
                },
                "Columns": [{"Name": "Id", "Type": "BIGINT"}],
                "ValidatedRowCount": 3
            }
            """;

        var legacy = JsonSerializer.Deserialize<DelimitedTextImportPlan>(json);

        Assert.NotNull(legacy);
        Assert.Equal(3, legacy.ValidatedRowCount);
        Assert.False(legacy.RepairOptions.HasEnabledRules);
        Assert.Null(legacy.RepairSummary);
        Assert.Null(legacy.ValidatedContentSha256);
        Assert.Empty(legacy.ManualCorrections);
        Assert.Empty(legacy.FragmentCorrections);

        var options = new CsvRepairOptions(SkipRepeatedHeaders: true);
        var summary = new CsvRepairSummary(0, 0, 0, 0, 0, 1);
        var changed = legacy.WithRepairOptions(options);

        Assert.Null(changed.ValidatedRowCount);
        Assert.Null(changed.RepairSummary);

        var contentSha256 = new string('A', 64);
        var validated = changed.WithValidation(2, summary, contentSha256);

        var roundTrip = JsonSerializer.Deserialize<DelimitedTextImportPlan>(
            JsonSerializer.Serialize(validated)
        );

        Assert.NotNull(roundTrip);
        Assert.Equal(2, roundTrip.ValidatedRowCount);
        Assert.Equal(options, roundTrip.RepairOptions);
        Assert.Equal(summary, roundTrip.RepairSummary);
        Assert.Equal(contentSha256, roundTrip.ValidatedContentSha256);

        var withDifferentOptions = roundTrip.WithRepairOptions(new CsvRepairOptions());

        Assert.Null(withDifferentOptions.ValidatedRowCount);
        Assert.Null(withDifferentOptions.RepairSummary);
        Assert.Null(withDifferentOptions.ValidatedContentSha256);

        var withTypes = roundTrip.WithTypes(["VARCHAR"]);

        Assert.Equal(options, withTypes.RepairOptions);
        Assert.Null(withTypes.ValidatedRowCount);
        Assert.Null(withTypes.RepairSummary);
        Assert.Null(withTypes.ValidatedContentSha256);

        var manualCorrection = new CsvManualCorrection(2, true, null);
        var withManual = roundTrip.WithManualCorrections([manualCorrection]);

        Assert.Null(withManual.ValidatedRowCount);
        Assert.Null(withManual.RepairSummary);
        Assert.Null(withManual.ValidatedContentSha256);
        Assert.Equal(manualCorrection, Assert.Single(withManual.WithTypes(["VARCHAR"]).ManualCorrections));

        var validatedManual = withManual.WithValidation(
            2,
            new CsvRepairSummary(0, 0, 0, 0, 0, 1, 0, 1),
            contentSha256
        );
        var manualRoundTrip = JsonSerializer.Deserialize<DelimitedTextImportPlan>(JsonSerializer.Serialize(validatedManual));

        Assert.NotNull(manualRoundTrip);
        Assert.Equal(manualCorrection, Assert.Single(manualRoundTrip.ManualCorrections));
        Assert.Equal(1L, manualRoundTrip.RepairSummary!.ManuallySkippedRecordCount);
        Assert.Empty(manualRoundTrip.WithManualCorrections([]).ManualCorrections);

        var fragment = new CsvFragmentCorrection(10, "\"", "");
        var withFragment = manualRoundTrip.WithFragmentCorrections([fragment]);

        Assert.Empty(withFragment.ManualCorrections);
        Assert.Null(withFragment.ValidatedRowCount);
        Assert.Null(withFragment.ValidatedContentSha256);

        var validatedFragment = withFragment.WithManualCorrections([manualCorrection]).WithValidation(
            2,
            new CsvRepairSummary(0, 0, 0, 0, 0, 1, 0, 1, 1),
            contentSha256
        );

        var fragmentRoundTrip = JsonSerializer.Deserialize<DelimitedTextImportPlan>(
            JsonSerializer.Serialize(validatedFragment)
        );

        Assert.NotNull(fragmentRoundTrip);
        Assert.Equal(fragment, Assert.Single(fragmentRoundTrip.FragmentCorrections));
        Assert.Equal(1L, fragmentRoundTrip.RepairSummary!.FragmentCorrectionCount);
        Assert.Equal(manualCorrection,
            Assert.Single(fragmentRoundTrip.WithFragmentCorrections([fragment]).ManualCorrections));
        Assert.Empty(fragmentRoundTrip.WithFragmentCorrections([]).ManualCorrections);
        Assert.Equal(fragment, Assert.Single(fragmentRoundTrip.WithTypes(["VARCHAR"]).FragmentCorrections));
    }

    [Fact]
    public void Plan_ShouldAcceptIncreasedCorrectionCountsAndRejectExcessEntries()
    {
        var plan = new DelimitedTextImportPlan(CreateConfiguration(), [new("Id", "VARCHAR")]);
        var manual = Enumerable.Range(2, DelimitedTextImportPlan.MaxManualCorrections)
            .Select(number => new CsvManualCorrection(number, true, null))
            .ToArray();
        var fragments = Enumerable.Range(0, DelimitedTextImportPlan.MaxFragmentCorrections)
            .Select(offset => new CsvFragmentCorrection(offset, "a", "b"))
            .ToArray();

        var corrected = plan.WithFragmentCorrections(fragments).WithManualCorrections(manual);

        Assert.Equal(10_000, corrected.ManualCorrections.Count);
        Assert.Equal(1000, corrected.FragmentCorrections.Count);

        Assert.Throws<ArgumentException>(() => corrected.WithManualCorrections(
            [.. manual, new CsvManualCorrection(DelimitedTextImportPlan.MaxManualCorrections + 2L, true, null)]
        ));
        Assert.Throws<ArgumentException>(() => corrected.WithFragmentCorrections(
            [.. fragments, new CsvFragmentCorrection(DelimitedTextImportPlan.MaxFragmentCorrections, "a", "b")]
        ));
    }

    [Fact]
    public void Plan_ShouldEnforceSharedTextBudgetAcrossBothCorrectionKinds()
    {
        var plan = new DelimitedTextImportPlan(CreateConfiguration(), [new("Id", "VARCHAR")]);
        var text = new string('a', DelimitedTextImportPlan.MaxReplacementChars);
        var fullReplacements = DelimitedTextImportPlan.MaxTotalReplacementChars / DelimitedTextImportPlan.MaxReplacementChars - 1;
        var manual = Enumerable.Range(2, fullReplacements)
            .Select(number => new CsvManualCorrection(number, false, text))
            .ToArray();
        var fragment = new CsvFragmentCorrection(
            0,
            "x",
            new string('b', DelimitedTextImportPlan.MaxReplacementChars - 1)
        );

        var corrected = plan.WithFragmentCorrections([fragment]).WithManualCorrections(manual);

        Assert.Equal(fullReplacements, corrected.ManualCorrections.Count);
        Assert.Equal(fragment, Assert.Single(corrected.FragmentCorrections));

        var largerFragment = fragment with { Replacement = fragment.Replacement + "b" };
        var largerPlan = plan.WithFragmentCorrections([largerFragment]);

        Assert.Throws<ArgumentException>(() => largerPlan.WithManualCorrections(manual));
    }

    [Fact]
    public void Constructor_ShouldRejectUnsupportedSourceFormat()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImportSession(
            Guid.NewGuid(),
            (ImportSourceFormat)999,
            "sales.csv",
            256,
            Now,
            TimeSpan.FromHours(24)
        ));
    }

    [Fact]
    public void Configuration_ShouldRejectUnsupportedValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DelimitedTextImportConfiguration(',', (CsvFileEncoding)100, true, '"', '"', false));
        Assert.Throws<ArgumentException>(() => new DelimitedTextImportConfiguration(',', CsvFileEncoding.Utf8, true, null, '"', false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DelimitedTextImportConfiguration(',', CsvFileEncoding.Utf8, true, 'x', null, false));
        Assert.Throws<ArgumentException>("delimiter", () => new DelimitedTextImportConfiguration(
            '\\', CsvFileEncoding.Utf8, true, '"', '\\', false));
    }

    [Theory]
    [InlineData('\0')]
    [InlineData('\r')]
    [InlineData('\n')]
    [InlineData('\u001f')]
    [InlineData('\uD800')]
    [InlineData('\uFEFF')]
    [InlineData('"')]
    public void Configuration_ShouldRejectInvalidDelimiter(char delimiter)
    {
        Assert.Throws<ArgumentException>("delimiter", () => CreateConfiguration(delimiter));
    }

    [Theory]
    [InlineData(ImportSourceFormat.Csv, true)]
    [InlineData((ImportSourceFormat)999, false)]
    public void Configuration_ShouldReportSupportedSourceFormats(
        ImportSourceFormat sourceFormat,
        bool expected)
    {
        IImportConfiguration configuration = CreateConfiguration();

        Assert.Equal(
            expected,
            configuration.SupportsSourceFormat(sourceFormat)
        );
    }

    [Fact]
    public void SetValidatedPlan_ShouldAcceptEquivalentConfigurationAndChangedColumnTypes()
    {
        var session = CreateSession();
        session.MarkReady(Now);

        var previewConfiguration = CreateConfiguration();
        var validatedConfiguration = CreateConfiguration();

        Assert.NotSame(previewConfiguration, validatedConfiguration);

        var preview = new DelimitedTextImportPlan(
            previewConfiguration,
            [new("Id", "VARCHAR")]
        );

        session.SetPreview(preview, Now);

        var validated = new DelimitedTextImportPlan(
            validatedConfiguration,
            [new("Id", "BIGINT")],
            validatedRowCount: 10
        );

        session.SetValidatedPlan(validated, Now);

        Assert.Same(validated, session.Plan);
        Assert.Equal(3L, session.Revision);
    }

    [Theory]
    [InlineData("Name", "Id")]
    [InlineData("Id", "Description")]
    public void SetValidatedPlan_ShouldRejectChangedColumnNamesOrOrder(
        string firstColumn,
        string secondColumn)
    {
        var session = CreateSession();
        session.MarkReady(Now);

        var configuration = CreateConfiguration();

        var preview = new DelimitedTextImportPlan(
            configuration,
            [
                new("Id", "VARCHAR"),
                new("Name", "VARCHAR")
            ]
        );

        session.SetPreview(preview, Now);

        var revision = session.Revision;

        var validated = new DelimitedTextImportPlan(
            configuration,
            [
                new(firstColumn, "VARCHAR"),
                new(secondColumn, "VARCHAR")
            ],
            validatedRowCount: 10
        );

        Assert.Throws<InvalidOperationException>(
            () => session.SetValidatedPlan(validated, Now)
        );

        Assert.Equal(revision, session.Revision);
        Assert.Same(preview, session.Plan);
    }

    [Theory]
    [InlineData("sales.csv")]
    [InlineData("sales.CSV")]
    [InlineData("sales.CsV")]
    public void Constructor_ShouldUseCanonicalStorageExtension(string fileName)
    {
        var session = new ImportSession(
            Guid.NewGuid(),
            ImportSourceFormat.Csv,
            fileName,
            1024,
            Now,
            TimeSpan.FromHours(24)
        );

        Assert.Equal(fileName, session.OriginalFileName);

        Assert.Equal(
            $"datasets/{session.DatasetId:N}/imports/{session.DatasetVersionId:N}/source.csv",
            session.SourceStorageKey
        );
    }

    [Theory]
    [InlineData(ImportSourceFormat.Csv, "data.CSV", ".csv")]
    [InlineData(ImportSourceFormat.Tsv, "data.TSV", ".tsv")]
    [InlineData(ImportSourceFormat.Xlsx, "data.XLSX", ".xlsx")]
    public void Session_ShouldUseCanonicalSourceExtension(
        ImportSourceFormat sourceFormat,
        string fileName,
        string extension)
    {
        var session = new ImportSession(
            Guid.NewGuid(),
            sourceFormat,
            fileName,
            100,
            DateTime.UtcNow,
            TimeSpan.FromHours(1)
        );

        Assert.Equal(sourceFormat, session.SourceFormat);
        Assert.Equal(fileName, session.OriginalFileName);

        Assert.Equal(
            $"datasets/{session.DatasetId:N}/imports/"
            + $"{session.DatasetVersionId:N}/source{extension}",
            session.SourceStorageKey
        );
    }

    [Theory]
    [InlineData(ImportSourceFormat.Csv, "data.tsv")]
    [InlineData(ImportSourceFormat.Tsv, "data.csv")]
    [InlineData(ImportSourceFormat.Xlsx, "data.csv")]
    [InlineData(ImportSourceFormat.Csv, "data.xlsx")]
    public void Session_ShouldRejectMismatchedSourceExtension(
        ImportSourceFormat sourceFormat,
        string fileName)
    {
        Assert.Throws<ArgumentException>(() => new ImportSession(
            Guid.NewGuid(),
            sourceFormat,
            fileName,
            100,
            DateTime.UtcNow,
            TimeSpan.FromHours(1)
        ));
    }

    [Theory]
    [InlineData(ImportSourceFormat.Csv, true)]
    [InlineData(ImportSourceFormat.Tsv, true)]
    [InlineData((ImportSourceFormat)999, false)]
    [InlineData(ImportSourceFormat.Xlsx, false)]
    public void DelimitedTextConfiguration_ShouldSupportExpectedFormats(
        ImportSourceFormat sourceFormat,
        bool expected)
    {
        var configuration = new DelimitedTextImportConfiguration(
            '\t',
            CsvFileEncoding.Utf8,
            true,
            '"',
            '"',
            false
        );

        Assert.Equal(
            expected,
            configuration.SupportsSourceFormat(sourceFormat)
        );
    }
}
