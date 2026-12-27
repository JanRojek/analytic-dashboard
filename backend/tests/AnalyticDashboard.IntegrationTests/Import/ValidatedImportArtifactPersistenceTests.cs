using AnalyticDashboard.Application.Common.Exceptions;
using AnalyticDashboard.Infrastructure.Services.Import;
using Microsoft.Extensions.Options;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Repositories;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class ValidatedImportArtifactPersistenceTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string SourceHash = new('A', 64);
    private static readonly string ParquetHash = new('B', 64);

    public ValidatedImportArtifactPersistenceTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    private static DelimitedTextImportPlan Plan() => new DelimitedTextImportPlan(
        new DelimitedTextImportConfiguration(';', CsvFileEncoding.Utf8, true, '"', '"', false),
        [new("Day", "DATE", "dd/MM/yyyy"), new("Amount", "DECIMAL(38,2)")])
        .WithRepairOptions(new CsvRepairOptions(SkipBlankRecords: true))
        .WithFragmentCorrections([new(5, "old", "new")])
        .WithManualCorrections([new(2, false, "1/2/2024;1.25")])
        .WithValidation(2, new CsvRepairSummary(0, 0, 0, 0, 1, 0, 1, 0, 1), SourceHash);

    private async Task<ImportSession> CreateSessionAsync()
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        var session = new ImportSession(Guid.NewGuid(), ImportSourceFormat.Tsv, "data.tsv", 120, now, TimeSpan.FromHours(1));
        session.MarkReady(now);
        var plan = Plan();
        session.SetPreview(new DelimitedTextImportPlan(plan.Configuration, plan.Columns), now);
        db.ImportSessions.Add(session);
        await db.SaveChangesAsync(Ct);
        return session;
    }

    private async Task<ValidatedImportArtifact> ReserveAsync(ImportSession session)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        return Assert.IsType<ValidatedImportArtifact>(
            await scope.ServiceProvider.GetRequiredService<IValidatedImportArtifactStore>().ReserveAsync(
                session.OwnerId, session.Id, session.Revision, 1024, DateTime.UtcNow.AddMinutes(5), Ct));
    }

    private async Task<long> ValidateAsync(ImportSession session, ValidatedImportArtifact artifact)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IValidatedImportArtifactStore>().CompleteValidationAsync(
            session.OwnerId, session.Id, artifact.Id, Plan(), 512, ParquetHash, _ => Task.CompletedTask, Ct);
    }

    private async Task<ImportSessionConfirmationResult> ConfirmAsync(ImportSession session, long revision)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IImportSessionConfirmationStore>().ConfirmAsync(
            session.Id, session.OwnerId, revision, "Data", Ct);
    }

    [Fact]
    public async Task Validation_ShouldRejectStaleReservationsAndRetirePriorEvidenceAtomically()
    {
        var session = await CreateSessionAsync();
        var first = await ReserveAsync(session);
        var second = await ReserveAsync(session);
        var revision = await ValidateAsync(session, first);
        Assert.Equal(session.Revision + 1, revision);
        await Assert.ThrowsAsync<OptimisticConcurrencyException>(() => ValidateAsync(session, second));

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var current = await db.ImportSessions.SingleAsync(item => item.Id == session.Id, Ct);
        Assert.True(current.RequiresValidatedArtifact);
        Assert.Equal(DelimitedPlanFingerprint.Compute(Plan()),
            DelimitedPlanFingerprint.Compute(Assert.IsType<DelimitedTextImportPlan>(current.Plan)));
        Assert.Equal(ValidatedImportArtifactState.Retired,
            (await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item => item.Id == second.Id, Ct)).State);

        var next = await ReserveAsync(current);
        var nextRevision = await ValidateAsync(current, next);
        Assert.IsType<ImportSessionConfirmationResult.Conflict>(await ConfirmAsync(session, revision));
        Assert.False(await scope.ServiceProvider.GetRequiredService<IValidatedImportArtifactStore>()
            .TryRetireReservationAsync(session.OwnerId, next.Id, Ct));

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(async () =>
        {
            current.SetConfiguration(Plan().Configuration, DateTime.UtcNow);
            await db.SaveChangesAsync(Ct);
        });
        db.ChangeTracker.Clear();
        var active = await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item => item.Id == next.Id, Ct);
        Assert.Equal(ValidatedImportArtifactState.Ready, active.State);
        Assert.Equal(ValidatedImportArtifactState.Retired,
            (await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item => item.Id == first.Id, Ct)).State);

        var reloaded = await db.ImportSessions.SingleAsync(item => item.Id == session.Id, Ct);
        Assert.Equal(nextRevision, reloaded.Revision);
        reloaded.SetConfiguration(Plan().Configuration, DateTime.UtcNow);
        await scope.ServiceProvider.GetRequiredService<IImportSessionRepository>()
            .SaveRevisionAsync(reloaded, nextRevision, Ct);
        Assert.False(reloaded.RequiresValidatedArtifact);
        Assert.Equal(ValidatedImportArtifactState.Retired,
            (await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item => item.Id == next.Id, Ct)).State);
    }

    [Fact]
    public async Task ConcurrentValidations_ShouldPublishOnlyOneReservationForTheSameRevision()
    {
        var session = await CreateSessionAsync();
        var first = await ReserveAsync(session);
        var second = await ReserveAsync(session);

        async Task<bool> TryValidateAsync(ValidatedImportArtifact artifact)
        {
            try
            {
                await ValidateAsync(session, artifact);
                return true;
            }
            catch (OptimisticConcurrencyException)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(TryValidateAsync(first), TryValidateAsync(second));
        Assert.Single(outcomes, success => success);
        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.ValidatedImportArtifacts.AsNoTracking()
            .Where(item => item.SessionId == session.Id).ToListAsync(Ct);
        var active = Assert.Single(stored, item => item.State == ValidatedImportArtifactState.Ready);
        Assert.Equal(outcomes[0] ? first.Id : second.Id, active.Id);
        Assert.Single(stored, item => item.State == ValidatedImportArtifactState.Retired);
        Assert.Equal(session.Revision + 1,
            (await db.ImportSessions.AsNoTracking().SingleAsync(item => item.Id == session.Id, Ct)).Revision);
    }

    [Fact]
    public async Task Database_ShouldEnforceOneActiveArtifactAndRejectMalformedEvidence()
    {
        var session = await CreateSessionAsync();
        var first = await ReserveAsync(session);
        var second = await ReserveAsync(session);
        await ValidateAsync(session, first);

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE validated_import_artifacts SET "State"='Ready', "PlanFingerprint"={SourceHash},
                    "PreparedContentSha256"={SourceHash}, "ParquetSha256"={ParquetHash}
                WHERE "Id"={second.Id}
                """, Ct));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
        var badHash = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE validated_import_artifacts SET "ParquetSha256"='invalid' WHERE "Id"={first.Id}
                """, Ct));
        Assert.Equal(PostgresErrorCodes.CheckViolation, badHash.SqlState);
    }

    [Fact]
    public async Task Confirm_ShouldRejectMissingEvidenceOrChangedPlanWithoutCreatingAJob()
    {
        var session = await CreateSessionAsync();
        var artifact = await ReserveAsync(session);
        var revision = await ValidateAsync(session, artifact);
        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE import_sessions SET "Plan"=jsonb_set("Plan", ARRAY['Columns','1','Type'], '"VARCHAR"')
            WHERE "Id"={session.Id}
            """, Ct);
        Assert.IsType<ImportSessionConfirmationResult.Conflict>(await ConfirmAsync(session, revision));
        await db.ValidatedImportArtifacts.Where(item => item.Id == artifact.Id).ExecuteDeleteAsync(Ct);
        Assert.IsType<ImportSessionConfirmationResult.Conflict>(await ConfirmAsync(session, revision));
        Assert.False(await db.ImportJobs.AnyAsync(job => job.DatasetVersionId == session.DatasetVersionId, Ct));
        Assert.False(await db.Datasets.AnyAsync(item => item.Id == session.DatasetId, Ct));
    }

    [Fact]
    public async Task ConfirmAndPublish_ShouldTransferExactlyOnceAndKeepTheArtifactAfterSessionExpiry()
    {
        var session = await CreateSessionAsync();
        var artifact = await ReserveAsync(session);
        var revision = await ValidateAsync(session, artifact);
        var confirmations = await Task.WhenAll(ConfirmAsync(session, revision), ConfirmAsync(session, revision));
        var accepted = Assert.IsType<ImportSessionConfirmationResult.Accepted>(confirmations[0]);
        Assert.Equal(accepted, confirmations[1]);
        Assert.IsType<ImportSessionConfirmationResult.Conflict>(await ConfirmAsync(session, revision - 1));

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var jobs = scope.ServiceProvider.GetRequiredService<IImportJobRepository>();
        var store = scope.ServiceProvider.GetRequiredService<IValidatedImportArtifactStore>();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IImportSessionLifecycleStore>();
        Assert.Equal(1, await db.ImportJobs.CountAsync(job => job.DatasetVersionId == session.DatasetVersionId, Ct));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE import_sessions SET "CreatedAtUtc"=clock_timestamp()-interval '2 hours',
                "ExpiresAtUtc"=clock_timestamp()-interval '1 hour' WHERE "Id"={session.Id}
            """, Ct);
        Assert.True(await lifecycle.ExpireNextAsync(Ct));
        Assert.False(await db.ImportSessions.AnyAsync(item => item.Id == session.Id, Ct));

        var first = Assert.IsType<ImportJobWorkItem>(await jobs.ClaimNextPendingAsync(Ct));
        Assert.Equal(accepted.ImportJobId, first.Job.Id);
        Assert.True(first.Job.RequiresValidatedArtifact);
        var assigned = Assert.IsType<ValidatedImportArtifact>(await store.GetForJobAsync(first, Ct));
        Assert.Equal(artifact.Id, assigned.Id);
        Assert.Equal(ValidatedImportArtifactState.Assigned, assigned.State);
        Assert.Equal(accepted.ImportJobId, assigned.JobId);
        var result = new ImportArtifact(assigned.StorageKey, 2, 2, 0, assigned.SizeBytes, ParquetHash);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            jobs.CompleteAsync(first, result with { ParquetSha256 = SourceHash }, Ct));
        db.ChangeTracker.Clear();
        Assert.Equal(DatasetVersionStatus.Pending,
            (await db.DatasetVersions.AsNoTracking().SingleAsync(item => item.Id == session.DatasetVersionId, Ct)).Status);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE import_jobs SET "LeaseExpiresAtUtc"=clock_timestamp()-interval '1 second'
            WHERE "Id"={first.Job.Id}
            """, Ct);
        Assert.True(await jobs.RecoverNextExpiredAsync(Ct));
        var retry = Assert.IsType<ImportJobWorkItem>(await jobs.ClaimNextPendingAsync(Ct));
        Assert.Equal(first.AttemptNumber + 1, retry.AttemptNumber);
        Assert.Equal(assigned.Id, (await store.GetForJobAsync(retry, Ct))!.Id);
        Assert.Equal(ImportJobCompletionOutcome.OwnershipLost, await jobs.CompleteAsync(first, result, Ct));
        Assert.Equal(ImportJobCompletionOutcome.Completed, await jobs.CompleteAsync(retry, result, Ct));
        Assert.Equal(ImportJobCompletionOutcome.AlreadyCompleted, await jobs.CompleteAsync(retry, result, Ct));
        Assert.False(await jobs.IsCompletedAsync(retry, result with { ParquetSha256 = SourceHash }, Ct));

        var published = await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item => item.Id == artifact.Id, Ct);
        var version = await db.DatasetVersions.AsNoTracking().SingleAsync(item => item.Id == session.DatasetVersionId, Ct);
        Assert.Equal(ValidatedImportArtifactState.Published, published.State);
        Assert.Equal(DatasetVersionStatus.Ready, version.Status);
        Assert.Equal(published.StorageKey, version.StorageKey);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Failure_ShouldRetireOnlyTerminalJobs(bool recover)
    {
        var session = await CreateSessionAsync();
        var artifact = await ReserveAsync(session);
        var revision = await ValidateAsync(session, artifact);
        await ConfirmAsync(session, revision);
        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var jobs = scope.ServiceProvider.GetRequiredService<IImportJobRepository>();
        var item = Assert.IsType<ImportJobWorkItem>(await jobs.ClaimNextPendingAsync(Ct));
        if (recover)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE import_jobs SET "LeaseExpiresAtUtc"=clock_timestamp()-interval '1 second',
                    "AttemptNumber"=3 WHERE "Id"={item.Job.Id}
                """, Ct);
            Assert.True(await jobs.RecoverNextExpiredAsync(Ct));
        }
        else
        {
            Assert.True(await jobs.TryFailAsync(item, "Invalid artifact", Ct));
        }

        Assert.Equal(ValidatedImportArtifactState.Retired,
            (await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(a => a.Id == artifact.Id, Ct)).State);
        Assert.Equal(DatasetVersionStatus.Failed,
            (await db.DatasetVersions.AsNoTracking().SingleAsync(v => v.Id == session.DatasetVersionId, Ct)).Status);
    }

    [Fact]
    public async Task MissingAssignedArtifact_ShouldNeverAllowLegacyPublication()
    {
        var session = await CreateSessionAsync();
        var artifact = await ReserveAsync(session);
        var revision = await ValidateAsync(session, artifact);
        await ConfirmAsync(session, revision);
        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var jobs = scope.ServiceProvider.GetRequiredService<IImportJobRepository>();
        var store = scope.ServiceProvider.GetRequiredService<IValidatedImportArtifactStore>();
        await db.ValidatedImportArtifacts.Where(item => item.Id == artifact.Id).ExecuteDeleteAsync(Ct);
        var work = Assert.IsType<ImportJobWorkItem>(await jobs.ClaimNextPendingAsync(Ct));
        Assert.True(work.Job.RequiresValidatedArtifact);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.GetForJobAsync(work, Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            jobs.CompleteAsync(work, new ImportArtifact("attempts/other.parquet", 2, 2, 0, 512), Ct));
        Assert.True(await jobs.TryFailAsync(work, "Missing artifact", Ct));
    }

    [Fact]
    public async Task Cancellation_ShouldRetireReadyAndReservedArtifacts()
    {
        var session = await CreateSessionAsync();
        var artifact = await ReserveAsync(session);
        await ValidateAsync(session, artifact);
        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var loaded = await db.ImportSessions.AsNoTracking().SingleAsync(item => item.Id == session.Id, Ct);
        var reservation = await ReserveAsync(loaded);
        var lifecycle = scope.ServiceProvider.GetRequiredService<IImportSessionLifecycleStore>();
        Assert.IsType<CancelImportSessionResult.Cancelled>(await lifecycle.CancelAsync(session.Id, session.OwnerId, Ct));
        var states = await db.ValidatedImportArtifacts.AsNoTracking()
            .Where(item => item.SessionId == session.Id).Select(item => item.State).ToListAsync(Ct);
        Assert.Equal(2, states.Count);
        Assert.All(states, state => Assert.Equal(ValidatedImportArtifactState.Retired, state));
        await Assert.ThrowsAsync<OptimisticConcurrencyException>(() => ValidateAsync(session, reservation));
        Assert.True(await db.StorageCleanupJobs.AnyAsync(item => item.DatasetId == session.DatasetId, Ct));
    }

    [Fact]
    public async Task Migration_ShouldPreserveAnExistingSessionAndPendingJob()
    {
        var postgres = new PostgresFixture();
        await postgres.InitializeAsync();
        try
        {
            await using var factory = new CustomWebApplicationFactory(postgres.ConnectionString);
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261215201955_AddImportPlanAndConfigurationDiscriminators", Ct);

            var owner = Guid.NewGuid();
            var session = Guid.NewGuid();
            var dataset = Guid.NewGuid();
            var version = Guid.NewGuid();
            var job = Guid.NewGuid();
            var source = $"datasets/{dataset:N}/imports/{version:N}/source.tsv";
            var plan = AnalyticDashboard.Infrastructure.Data.Serialization.ImportJsonSerializer.SerializePlan(Plan());
            var configuration = AnalyticDashboard.Infrastructure.Data.Serialization.ImportJsonSerializer.SerializeConfiguration(Plan().Configuration);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO import_sessions ("Id","OwnerId","DatasetId","DatasetVersionId","SourceFormat",
                    "OriginalFileName","FileSizeBytes","SourceStorageKey","Status","Revision","CreatedAtUtc","ExpiresAtUtc",
                    "Configuration","Plan","ConfirmedImportJobId")
                VALUES ({session},{owner},{dataset},{version},'Tsv','data.tsv',120,{source},'Confirmed',4,
                    clock_timestamp(),clock_timestamp()+interval '1 hour',CAST({configuration} AS jsonb),CAST({plan} AS jsonb),{job})
                """, Ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO datasets ("Id","OwnerId","Name","CreatedAtUtc","LastUpdatedAtUtc")
                VALUES ({dataset},{owner},'Legacy',clock_timestamp(),clock_timestamp())
                """, Ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dataset_versions ("Id","DatasetId","VersionNumber","SourceFormat","OriginalFileName","Status","CreatedAtUtc")
                VALUES ({version},{dataset},1,'Tsv','data.tsv','Pending',clock_timestamp())
                """, Ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO import_jobs ("Id","DatasetVersionId","SourceFormat","SourceFileName","SourceStorageKey",
                    "Plan","Status","CreatedAtUtc","AttemptNumber")
                VALUES ({job},{version},'Tsv','data.tsv',{source},CAST({plan} AS jsonb),'Pending',clock_timestamp(),0)
                """, Ct);
            await db.Database.MigrateAsync(Ct);
            Assert.False(db.Database.HasPendingModelChanges());
            var saved = await db.ImportSessions.AsNoTracking().SingleAsync(item => item.Id == session, Ct);
            var pending = await db.ImportJobs.AsNoTracking().SingleAsync(item => item.Id == job, Ct);
            Assert.False(saved.RequiresValidatedArtifact);
            Assert.False(pending.RequiresValidatedArtifact);
            Assert.Equal(DelimitedPlanFingerprint.Compute(Plan()),
                DelimitedPlanFingerprint.Compute(Assert.IsType<DelimitedTextImportPlan>(pending.Plan)));
            Assert.Equal(saved.ConfirmedImportJobId, pending.Id);

            var store = new ValidatedImportArtifactStore(db, new OwnerWriteTransactionFactory(db), TimeProvider.System,
                Options.Create(new ImportArtifactRetentionOptions()));
            var work = new ImportJobWorkItem(pending, await db.DatasetVersions.SingleAsync(Ct),
                await db.Datasets.SingleAsync(Ct), 0);
            Assert.Null(await store.GetForJobAsync(work, Ct));
        }
        finally
        {
            await postgres.DisposeAsync();
        }
    }
}
