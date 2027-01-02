using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.UnitTests.Datasets;

public sealed class ValidatedImportArtifactTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly string SourceHash = new('A', 64);
    private static readonly string ParquetHash = new('B', 64);

    private static DelimitedTextImportPlan Preview() => new(
        new DelimitedTextImportConfiguration(';', CsvFileEncoding.Utf8, true, '"', '"', false),
        [new("Day", "DATE", "dd/MM/yyyy"), new("Amount", "DECIMAL(38,2)")]);

    private static DelimitedTextImportPlan Validated() => Preview().WithValidation(
        2, new CsvRepairSummary(0, 0, 0, 0, 0, 0), SourceHash);

    private static ImportSession Session()
    {
        var session = new ImportSession(Guid.NewGuid(), ImportSourceFormat.Csv, "data.csv", 200, Now,
            TimeSpan.FromHours(1));
        session.MarkReady(Now);
        session.SetPreview(Preview(), Now);
        return session;
    }

    private static ValidatedImportArtifact Reserve(ImportSession session) =>
        ValidatedImportArtifact.Reserve(session, session.Revision, 1024, Now, Now.AddMinutes(5));

    [Fact]
    public void Reservation_ShouldBindOnlyTheExpectedSessionAndRevision()
    {
        var session = Session();
        var artifact = Reserve(session);
        Assert.Equal(session.OwnerId, artifact.OwnerId);
        Assert.Equal(session.Id, artifact.SessionId);
        Assert.Equal(session.Revision + 1, artifact.ValidatedRevision);
        Assert.Equal(session.DatasetId, artifact.DatasetId);
        Assert.Equal(session.DatasetVersionId, artifact.DatasetVersionId);
        Assert.Equal(session.SourceStorageKey, artifact.SourceStorageKey);
        Assert.NotEqual(artifact.StorageKey, Reserve(session).StorageKey);

        Assert.Throws<InvalidOperationException>(() => artifact.CompleteValidation(Session(), Validated(), 512, ParquetHash, Now));
        Assert.Throws<InvalidOperationException>(() => artifact.CompleteValidation(session, Validated(), 512, ParquetHash, Now.AddMinutes(5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => artifact.CompleteValidation(session, Validated(), 1025, ParquetHash, Now));
        Assert.Throws<ArgumentException>(() => artifact.CompleteValidation(session, Validated(), 512, "invalid", Now));
        Assert.Throws<ArgumentException>(() => artifact.CompleteValidation(session, Preview().WithValidation(2), 512, ParquetHash, Now));
        Assert.Equal(ValidatedImportArtifactState.Reserved, artifact.State);
        Assert.False(session.RequiresValidatedArtifact);

        session.SetPreview(Preview(), Now);
        Assert.Throws<InvalidOperationException>(() => artifact.CompleteValidation(session, Validated(), 512, ParquetHash, Now));
        artifact.Retire();
        Assert.Throws<InvalidOperationException>(artifact.Retire);
    }

    [Fact]
    public void Assignment_ShouldRequireTheSamePlanAndPreventPrematureRetirement()
    {
        var session = Session();
        var artifact = Reserve(session);
        var plan = Validated();
        artifact.CompleteValidation(session, plan, 512, ParquetHash, Now);
        Assert.Equal(ValidatedImportArtifactState.Ready, artifact.State);
        Assert.True(session.RequiresValidatedArtifact);
        Assert.Equal(artifact.ValidatedRevision, session.Revision);
        Assert.Equal(512, artifact.SizeBytes);
        Assert.Equal(SourceHash, artifact.PreparedContentSha256);
        Assert.Equal(ParquetHash, artifact.ParquetSha256);
        Assert.Throws<InvalidOperationException>(() => session.MarkConfirmed(Guid.NewGuid(), Now));
        Assert.Throws<InvalidOperationException>(() => artifact.CompleteValidation(session, plan, 512, ParquetHash, Now));

        var changed = plan.WithTypes(["DATE", "VARCHAR"]).WithValidation(2, plan.RepairSummary, SourceHash);
        var other = ImportJob.CreateValidated(session.SourceFormat, session.DatasetVersionId,
            session.OriginalFileName, session.SourceStorageKey, changed);
        Assert.Throws<InvalidOperationException>(() => artifact.Assign(session, other, Now));

        var job = ImportJob.CreateValidated(session.SourceFormat, session.DatasetVersionId,
            session.OriginalFileName, session.SourceStorageKey, plan);
        artifact.Assign(session, job, Now);
        Assert.Equal(ValidatedImportArtifactState.Assigned, artifact.State);
        Assert.True(job.RequiresValidatedArtifact);
        Assert.False(session.RequiresValidatedArtifact);
        Assert.True(artifact.IsAssignedTo(job, session.OwnerId, session.DatasetId));
        Assert.False(artifact.IsAssignedTo(job, Guid.NewGuid(), session.DatasetId));
        Assert.False(artifact.IsAssignedTo(job, session.OwnerId, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => artifact.Assign(session, job, Now));
        Assert.Throws<InvalidOperationException>(artifact.Retire);
        Assert.Throws<InvalidOperationException>(() => artifact.RetireFailedJob(job));
        job.MarkFailed("Failed");
        artifact.RetireFailedJob(job);
        Assert.Equal(ValidatedImportArtifactState.Retired, artifact.State);
    }

    [Fact]
    public void StructuredFingerprint_ShouldBindOriginalRecordAndSourceWithoutChangingV1()
    {
        var correction = new CsvManualCorrection(2, false, "1/2/2024;1.25") { OriginalRecordSha256 = SourceHash };
        var summary = new CsvRepairSummary(0, 0, 0, 0, 0, 0, 1, 0, 0);
        DelimitedTextImportPlan Approve(CsvManualCorrection item, string source) =>
            Preview().WithManualCorrections([item], source).WithValidation(2, summary, SourceHash);

        var plan = Approve(correction, SourceHash);
        var fingerprint = DelimitedPlanFingerprint.Compute(plan);
        Assert.Equal(2, DelimitedPlanFingerprint.VersionFor(plan));
        Assert.Throws<ArgumentOutOfRangeException>(() => DelimitedPlanFingerprint.Compute(plan, 1));
        Assert.NotEqual(fingerprint, DelimitedPlanFingerprint.Compute(Approve(correction, ParquetHash)));
        Assert.NotEqual(fingerprint, DelimitedPlanFingerprint.Compute(
            Approve(correction with { OriginalRecordSha256 = ParquetHash }, SourceHash)));
        Assert.Throws<ArgumentException>(() => Preview().WithManualCorrections([correction]));
        Assert.Equal(1, DelimitedPlanFingerprint.VersionFor(Validated()));
    }

    [Fact]
    public void Fingerprint_ShouldCoverValidationEvidenceAndAllCorrections()
    {
        var plan = Preview()
            .WithRepairOptions(new CsvRepairOptions(SkipBlankRecords: true))
            .WithFragmentCorrections([new(5, "old", "new")])
            .WithManualCorrections([new(2, false, "1/2/2024;1.25")]);
        var summary = new CsvRepairSummary(0, 0, 0, 0, 1, 0, 1, 0, 1);
        var validated = plan.WithValidation(2, summary, SourceHash);
        var fingerprint = DelimitedPlanFingerprint.Compute(validated);
        Assert.Equal("FD85F94864418195702CC4D628ABA9D49656B3A211A3B61BFBA58E672CF2C66D", fingerprint);
        Assert.Equal(fingerprint, DelimitedPlanFingerprint.Compute(plan.WithValidation(2, summary, SourceHash)));
        Assert.Throws<ArgumentOutOfRangeException>(() => DelimitedPlanFingerprint.Compute(validated, 2));
        Assert.Throws<ArgumentException>(() => DelimitedPlanFingerprint.Compute(plan));

        DelimitedTextImportPlan[] changes =
        [
            plan.WithValidation(3, summary, SourceHash),
            plan.WithValidation(2, summary with { SkippedBlankRecordCount = 2 }, SourceHash),
            plan.WithValidation(2, summary, ParquetHash),
            plan.WithManualCorrections([new(2, false, "1/2/2024;1.26")]).WithValidation(2, summary, SourceHash),
            plan.WithFragmentCorrections([new(5, "old", "newer")]).WithManualCorrections(plan.ManualCorrections)
                .WithValidation(2, summary, SourceHash),
            plan.WithTypes(["DATE", "DECIMAL(38,2)"], ["MM/dd/yyyy", null]).WithValidation(2, summary, SourceHash),
            new(plan.Configuration, plan.Columns, 2, plan.RepairOptions, summary, SourceHash,
                plan.ManualCorrections, plan.FragmentCorrections)
        ];
        Assert.All(changes, change => Assert.NotEqual(fingerprint, DelimitedPlanFingerprint.Compute(change)));
    }
}
