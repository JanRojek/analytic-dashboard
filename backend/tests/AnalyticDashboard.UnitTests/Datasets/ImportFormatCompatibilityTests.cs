using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.UnitTests.Datasets;

public sealed class ImportFormatCompatibilityTests
{
    private static readonly DateTime Now =
        new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SetConfiguration_ShouldRejectIncompatibleConfiguration()
    {
        var session = CreateReadySession();
        var revision = session.Revision;

        Assert.Throws<ArgumentException>(() =>
            session.SetConfiguration(new UnsupportedConfiguration(), Now)
        );

        Assert.Equal(revision, session.Revision);
        Assert.Null(session.Configuration);
        Assert.Null(session.Plan);
    }

    [Fact]
    public void SetPreview_ShouldRejectIncompatiblePlan()
    {
        var session = CreateReadySession();
        var revision = session.Revision;

        var plan = new TestPlan(new UnsupportedConfiguration(), null);

        Assert.Throws<ArgumentException>(() =>
            session.SetPreview(plan, Now)
        );

        Assert.Equal(revision, session.Revision);
        Assert.Null(session.Configuration);
        Assert.Null(session.Plan);
    }

    [Fact]
    public void SetValidatedPlan_ShouldRejectDifferentPlanType()
    {
        var session = CreateReadySession();
        var configuration = CreateConfiguration();

        var preview = new DelimitedTextImportPlan(
            configuration,
            [new("Id", "BIGINT")]
        );

        session.SetPreview(preview, Now);

        var revision = session.Revision;
        var incompatiblePlan = new TestPlan(configuration, 10);

        Assert.Throws<InvalidOperationException>(() =>
            session.SetValidatedPlan(incompatiblePlan, Now)
        );

        Assert.Equal(revision, session.Revision);
        Assert.Same(preview, session.Plan);
        Assert.Same(configuration, session.Configuration);
    }

    [Fact]
    public void CreateValidated_ShouldRejectIncompatibleConfiguration()
    {
        var plan = new TestPlan(new UnsupportedConfiguration(), 10);

        Assert.Throws<ArgumentException>(() =>
            ImportJob.CreateValidated(
                ImportSourceFormat.Csv,
                Guid.NewGuid(),
                "sales.csv",
                "source.csv",
                plan
            )
        );
    }

    private static ImportSession CreateReadySession()
    {
        var session = new ImportSession(
            Guid.NewGuid(),
            ImportSourceFormat.Csv,
            "sales.csv",
            1024,
            Now,
            TimeSpan.FromHours(24)
        );

        session.MarkReady(Now);

        return session;
    }

    private static DelimitedTextImportConfiguration CreateConfiguration()
    {
        return new DelimitedTextImportConfiguration(
            ',',
            CsvFileEncoding.Utf8,
            true,
            '"',
            '"',
            false
        );
    }

    private sealed class UnsupportedConfiguration : IImportConfiguration
    {
        public bool SupportsSourceFormat(ImportSourceFormat sourceFormat)
        {
            return false;
        }
    }

    private sealed record TestPlan(
        IImportConfiguration Configuration,
        int? ValidatedRowCount
    ) : IImportPlan
    {
        public IReadOnlyList<ImportColumnDefinition> Columns => [new("Value", "VARCHAR")];

        public bool HasSameColumnNamesAs(IImportPlan other)
        {
            return other is TestPlan;
        }
    }
}
