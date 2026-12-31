using System.Security.Cryptography;
using System.Text;

using AnalyticDashboard.Application.Common.Exceptions;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Repositories;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using AnalyticDashboard.Infrastructure.Services.DuckDb;
using DuckDB.NET.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.IntegrationTests.Import;

[Collection<ImportPreviewAndValidationCollection>]
public sealed class PreparedImportTests(ApiFixture fixture) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly List<ImportSession> _sessions = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var lifecycle = services.GetRequiredService<IImportSessionLifecycleStore>();
        foreach (var session in _sessions)
        {
            if (await lifecycle.CancelAsync(session.Id, session.OwnerId, Ct)
                is CancelImportSessionResult.AlreadyConfirmed)
            {
                await services.GetRequiredService<IDatasetDeletionStore>()
                    .DeleteAsync(session.DatasetId, session.OwnerId, Ct);
            }
        }

        await DrainAsync(services);
    }

    private async Task<ImportSession> CreateSessionAsync(ImportSourceFormat format = ImportSourceFormat.Csv)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var storage = services.GetRequiredService<LocalFileStorage>();
        var tsv = format == ImportSourceFormat.Tsv;
        var delimiter = tsv ? '\t' : ';';
        var encoding = tsv ? Encoding.Unicode : CodePagesEncodingProvider.Instance.GetEncoding(1250)!;
        var text = $"City{delimiter}Amount{delimiter}Stamp{delimiter}Note\r\n"
            + $"Łódź{delimiter}999999999999999999999999999999999999.99{delimiter}2024-01-02T00:15:00.123456+05:30\r\n"
            + $"Gdańsk{delimiter}-0.01{delimiter}1969-12-31T23:59:59.999999Z{delimiter}ok\r\n";
        var data = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
        var now = DateTime.UtcNow;
        var session = new ImportSession(Guid.NewGuid(), format, "data" + format.GetFileExtension(),
            data.Length, now, TimeSpan.FromHours(1));
        var settings = new DelimitedTextImportConfiguration(delimiter,
            tsv ? CsvFileEncoding.Utf16Le : CsvFileEncoding.Windows1250, true, '"', '"', false);
        session.MarkReady(now);
        session.SetPreview(new DelimitedTextImportPlan(settings,
            [new("City", "VARCHAR"), new("Amount", "DECIMAL(38,2)"), new("Stamp", "TIMESTAMPTZ"), new("Note", "VARCHAR")]), now);
        db.ImportSessions.Add(session);
        await db.SaveChangesAsync(Ct);
        _sessions.Add(session);
        await storage.SaveAsync(session.SourceStorageKey, new MemoryStream(data), Ct);
        return session;
    }

    private async Task<ImportSessionValidationResult> ValidateAsync(
        ImportSession session, long revision, ImportArtifactRetentionOptions? limits = null,
        ImportAnalysisContext? analysis = null)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var handler = services.GetRequiredService<ImportSessionValidationHandler>();
        if (limits is not null)
        {
            await using var testServices = new ServiceCollection()
                .AddScoped<IValidatedImportArtifactStore>(_ => new ValidatedImportArtifactStore(
                    services.GetRequiredService<AppDbContext>(), new OwnerWriteTransactionFactory(
                        services.GetRequiredService<AppDbContext>()), TimeProvider.System, Options.Create(limits)))
                .BuildServiceProvider();
            var validator = new DuckDbCsvImportValidator(services.GetRequiredService<LocalFileStorage>(),
                services.GetRequiredService<DuckDbCsvImporter>(), NullLogger<DuckDbCsvImportValidator>.Instance,
                testServices.GetRequiredService<IServiceScopeFactory>(), analysis: analysis);
            handler = new ImportSessionValidationHandler(services.GetRequiredService<IImportSessionRepository>(),
                validator, TimeProvider.System);
            return await handler.HandleAsync(session.Id, session.OwnerId, revision, null,
                new CsvRepairOptions(PadMissingTrailingFields: true), null, null, Ct);
        }

        return await handler.HandleAsync(session.Id, session.OwnerId, revision, null,
            new CsvRepairOptions(PadMissingTrailingFields: true), null, null, Ct);
    }

    private async Task<ImportSessionConfirmationResult> ConfirmAsync(ImportSession session, long revision)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IImportSessionConfirmationStore>()
            .ConfirmAsync(session.Id, session.OwnerId, revision, "Data", Ct);
    }

    private async Task<ValidatedImportArtifact> ReadyAsync(ImportSession session)
    {
        var result = Assert.IsType<ImportSessionValidationResult.Success>(await ValidateAsync(session, session.Revision));
        Assert.Equal(1, result.Plan.RepairSummary!.PaddedRecordCount);
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var artifact = await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item => item.SessionId == session.Id, Ct);
        Assert.Equal(ValidatedImportArtifactState.Ready, artifact.State);
        Assert.Equal(result.Revision, artifact.ValidatedRevision);
        Assert.Equal(result.Plan.ValidatedContentSha256, artifact.PreparedContentSha256);
        Assert.False(await db.Datasets.AnyAsync(item => item.Id == session.DatasetId, Ct));
        return artifact;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkspaceAnalysis_ShouldPublishItsValidatedRevision(bool retain)
    {
        var session = await CreateSessionAsync(ImportSourceFormat.Tsv);
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var storage = services.GetRequiredService<LocalFileStorage>();
        var context = new ImportAnalysisContext();
        var registry = services.GetRequiredService<ImportAnalysisRegistry>();
        var id = Guid.NewGuid();
        var (entry, _) = await registry.BeginAsync(id, session.OwnerId, session.Id, session.Revision,
            session.ExpiresAtUtc, storage, context, Ct);
        try
        {
            var limits = new ImportArtifactRetentionOptions();
            if (!retain)
                limits.HostBudgetBytes = 0;
            var validated = Assert.IsType<ImportSessionValidationResult.Success>(
                await ValidateAsync(session, session.Revision, limits, context));
            registry.Finish(entry!, validated.Revision, null);
            var result = Assert.IsType<ImportAnalysisStatus>(registry.Read(session.OwnerId, session.Id, id,
                validated.Revision, null, 0, 50, null, null, out _));
            Assert.Equal("complete", result.State);
            Assert.Equal(64, result.SettingsKey!.Length);
            Assert.Equal(0, result.IndexBytes);
            Assert.Empty(result.Groups);
            var db = services.GetRequiredService<AppDbContext>();
            var artifact = await db.ValidatedImportArtifacts.AsNoTracking().SingleOrDefaultAsync(
                a => a.SessionId == session.Id, Ct);
            Assert.Equal(retain, artifact is not null);
            await ConfirmAsync(session, result.ValidatedRevision!.Value);
            await ProcessAsync();
            var version = await db.DatasetVersions.AsNoTracking().SingleAsync(v => v.Id == session.DatasetVersionId, Ct);
            Assert.Equal(DatasetVersionStatus.Ready, version.Status);
            if (retain)
                Assert.Equal(artifact!.StorageKey, version.StorageKey);
            else
                Assert.Contains("/attempts/", version.StorageKey);
        }
        finally
        {
            registry.Cancel(session.OwnerId, session.Id, id);
        }
    }

    private async Task ProcessAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<ImportJobProcessor>().ProcessNextAsync(Ct));
    }

    [Theory]
    [InlineData(ImportSourceFormat.Csv)]
    [InlineData(ImportSourceFormat.Tsv)]
    public async Task ValidationAndWorker_ShouldPublishTheExactFileWithoutASecondResult(ImportSourceFormat format)
    {
        var session = await CreateSessionAsync(format);
        var artifact = await ReadyAsync(session);
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var storage = services.GetRequiredService<LocalFileStorage>();
        var path = await storage.ExecuteWithReadLeaseAsync(artifact.StorageKey, (path, _) => Task.FromResult(path), Ct);
        var original = File.ReadAllBytes(path);
        Assert.Equal(artifact.SizeBytes, original.LongLength);
        Assert.Equal(artifact.ParquetSha256, Convert.ToHexString(SHA256.HashData(original)));
        var lastWrite = File.GetLastWriteTimeUtc(path);

        var confirmations = await Task.WhenAll(ConfirmAsync(session, artifact.ValidatedRevision),
            ConfirmAsync(session, artifact.ValidatedRevision));
        Assert.IsType<ImportSessionConfirmationResult.Accepted>(confirmations[0]);
        Assert.Equal(confirmations[0], confirmations[1]);
        await ProcessAsync();

        var version = await db.DatasetVersions.AsNoTracking().SingleAsync(item => item.Id == session.DatasetVersionId, Ct);
        Assert.Equal(DatasetVersionStatus.Ready, version.Status);
        Assert.Equal(artifact.StorageKey, version.StorageKey);
        Assert.Equal(1, version.QualityIssueCount);
        Assert.Equal(lastWrite, File.GetLastWriteTimeUtc(path));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path))!, "attempts")));
        Assert.Equal(ValidatedImportArtifactState.Published,
            (await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item => item.Id == artifact.Id, Ct)).State);
        await DrainAsync(services);
        Assert.True(File.Exists(path));

        await using var connection = new DuckDBConnection("DataSource=:memory:");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT City, Amount::VARCHAR, epoch_us(Stamp), Note FROM read_parquet($p) ORDER BY Stamp DESC";
        command.Parameters.Add(new DuckDBParameter("p", DuckDbPath.ForFile(path)));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal("Łódź", reader.GetString(0));
        Assert.Equal("999999999999999999999999999999999999.99", reader.GetString(1));
        Assert.Equal(1704134700123456, reader.GetInt64(2));
        Assert.True(reader.IsDBNull(3));
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal(-1, reader.GetInt64(2));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    [InlineData("size")]
    [InlineData("plan")]
    [InlineData("metadata")]
    [InlineData("source")]
    public async Task IntegrityFailure_ShouldBePermanentAndNeverReconvert(string failure)
    {
        var session = await CreateSessionAsync();
        var artifact = await ReadyAsync(session);
        var confirmation = Assert.IsType<ImportSessionConfirmationResult.Accepted>(
            await ConfirmAsync(session, artifact.ValidatedRevision));
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var storage = services.GetRequiredService<LocalFileStorage>();
        var path = await storage.ExecuteWithReadLeaseAsync(artifact.StorageKey, (path, _) => Task.FromResult(path), Ct);

        switch (failure)
        {
            case "missing":
                File.Delete(path);
                break;
            case "corrupt":
                var data = File.ReadAllBytes(path);
                data[8] ^= 1;
                File.WriteAllBytes(path, data);
                break;
            case "size":
                File.AppendAllText(path, "x");
                break;
            case "plan":
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE import_jobs SET "Plan"=jsonb_set("Plan", ARRAY['Columns','1','Type'], '"VARCHAR"')
                    WHERE "Id"={confirmation.ImportJobId}
                    """, Ct);
                break;
            case "metadata":
                await db.ValidatedImportArtifacts.Where(item => item.Id == artifact.Id).ExecuteDeleteAsync(Ct);
                break;
            case "source":
                var source = await storage.ExecuteWithReadLeaseAsync(session.SourceStorageKey, (path, _) => Task.FromResult(path), Ct);
                var content = File.ReadAllBytes(source);
                content[Array.IndexOf(content, (byte)'9')] = (byte)'8';
                File.WriteAllBytes(source, content);
                break;
        }

        await ProcessAsync();
        var job = await db.ImportJobs.AsNoTracking().SingleAsync(item => item.Id == confirmation.ImportJobId, Ct);
        Assert.Equal(ImportJobStatus.Failed, job.Status);
        Assert.Equal(1, job.AttemptNumber);
        Assert.True(job.RequiresValidatedArtifact);
        var version = await db.DatasetVersions.AsNoTracking().SingleAsync(item => item.Id == session.DatasetVersionId, Ct);
        Assert.Equal(DatasetVersionStatus.Failed, version.Status);
        Assert.Null(version.StorageKey);
        Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path))!, "attempts")));
        if (failure != "metadata")
        {
            Assert.Equal(ValidatedImportArtifactState.Retired,
                (await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item => item.Id == artifact.Id, Ct)).State);
            await DrainAsync(services);
            Assert.False(File.Exists(path));
            Assert.False(await db.ValidatedImportArtifacts.AnyAsync(item => item.Id == artifact.Id, Ct));
        }
    }

    private static async Task DrainAsync(IServiceProvider services)
    {
        var cleanup = services.GetRequiredService<StorageCleanupProcessor>();
        for (var i = 0; i < 20 && await cleanup.ProcessNextAsync(Ct); i++) {}
    }

    [Fact]
    public async Task BudgetFallback_ShouldInvalidateThePreviousFileAndUseTheLegacyExecutor()
    {
        var session = await CreateSessionAsync();
        var first = await ReadyAsync(session);
        var result = Assert.IsType<ImportSessionValidationResult.Success>(await ValidateAsync(
            session, first.ValidatedRevision, new ImportArtifactRetentionOptions { HostBudgetBytes = 0 }));
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var storage = services.GetRequiredService<LocalFileStorage>();
        Assert.False((await db.ImportSessions.AsNoTracking().SingleAsync(item => item.Id == session.Id, Ct))
            .RequiresValidatedArtifact);
        Assert.Equal(ValidatedImportArtifactState.Retired,
            (await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item => item.Id == first.Id, Ct)).State);
        Assert.True(await storage.ExistsAsync(first.StorageKey, Ct));
        await DrainAsync(services);
        Assert.False(await storage.ExistsAsync(first.StorageKey, Ct));
        await ConfirmAsync(session, result.Revision);
        await ProcessAsync();
        var job = await db.ImportJobs.AsNoTracking().SingleAsync(item => item.DatasetVersionId == session.DatasetVersionId, Ct);
        Assert.False(job.RequiresValidatedArtifact);
        Assert.Equal(ImportJobStatus.Completed, job.Status);
        var version = await db.DatasetVersions.AsNoTracking().SingleAsync(item => item.Id == session.DatasetVersionId, Ct);
        Assert.Contains("/attempts/", version.StorageKey);
    }

    [Fact]
    public async Task Confirm_ShouldRetireOutstandingReservationsAndPreventLateInstallation()
    {
        var session = await CreateSessionAsync();
        var active = await ReadyAsync(session);
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var store = services.GetRequiredService<IValidatedImportArtifactStore>();
        var pending = Assert.IsType<ValidatedImportArtifact>(await store.ReserveAsync(session.OwnerId, session.Id,
            active.ValidatedRevision, 1024, DateTime.UtcNow.AddMinutes(1), Ct));
        await ConfirmAsync(session, active.ValidatedRevision);
        var results = await db.ValidatedImportArtifacts.AsNoTracking().Where(item => item.SessionId == session.Id)
            .ToListAsync(Ct);
        Assert.Equal(ValidatedImportArtifactState.Retired, results.Single(item => item.Id == pending.Id).State);
        Assert.Equal(ValidatedImportArtifactState.Assigned, results.Single(item => item.Id == active.Id).State);
        var installed = false;
        var plan = (DelimitedTextImportPlan)(await db.ImportSessions.AsNoTracking().SingleAsync(item => item.Id == session.Id, Ct)).Plan!;
        await Assert.ThrowsAsync<OptimisticConcurrencyException>(() =>
            store.CompleteValidationAsync(session.OwnerId, session.Id, pending.Id, plan, 512, active.ParquetSha256!,
                _ => { installed = true; return Task.CompletedTask; }, Ct));
        Assert.False(installed);
        await DrainAsync(services);
        await ProcessAsync();
        Assert.True(await services.GetRequiredService<LocalFileStorage>().ExistsAsync(active.StorageKey, Ct));
    }

    [Fact]
    public async Task Revalidation_ShouldReplaceOnlyTheWinningArtifactAndCleanUpTheOldFile()
    {
        var session = await CreateSessionAsync();
        var first = await ReadyAsync(session);
        var results = await Task.WhenAll(ValidateAsync(session, first.ValidatedRevision),
            ValidateAsync(session, first.ValidatedRevision));
        var winner = Assert.Single(results.OfType<ImportSessionValidationResult.Success>());
        Assert.All(results.Where(item => item != winner), item =>
            Assert.True(item is ImportSessionValidationResult.Conflict
                or ImportSessionValidationResult.Failed { Failure: CsvPreviewFailure.Busy }));
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var store = services.GetRequiredService<IValidatedImportArtifactStore>();
        var storage = services.GetRequiredService<LocalFileStorage>();
        var ready = await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item =>
            item.SessionId == session.Id && item.State == ValidatedImportArtifactState.Ready, Ct);
        Assert.Equal(winner.Revision, ready.ValidatedRevision);
        Assert.NotEqual(first.StorageKey, ready.StorageKey);
        Assert.False(await store.TryRetireReservationAsync(session.OwnerId, ready.Id, Ct));
        Assert.IsType<ImportSessionConfirmationResult.Conflict>(await ConfirmAsync(session, first.ValidatedRevision));
        await DrainAsync(services);
        Assert.False(await storage.ExistsAsync(first.StorageKey, Ct));
        Assert.True(await storage.ExistsAsync(ready.StorageKey, Ct));
        Assert.IsType<ImportSessionConfirmationResult.Accepted>(await ConfirmAsync(session, winner.Revision));
        await ProcessAsync();
    }

    [Fact]
    public async Task Cleanup_ShouldRetryAfterAnActiveReaderAndPreserveRetiredAccountingOnDatasetDeletion()
    {
        var session = await CreateSessionAsync();
        var artifact = await ReadyAsync(session);
        await ConfirmAsync(session, artifact.ValidatedRevision);
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var jobs = services.GetRequiredService<IImportJobRepository>();
        var storage = services.GetRequiredService<LocalFileStorage>();
        var item = Assert.IsType<ImportJobWorkItem>(await jobs.ClaimNextPendingAsync(Ct));
        Assert.True(await jobs.TryFailAsync(item, "Failed", Ct));
        await storage.ExecuteWithReadLeaseAsync(session.SourceStorageKey, artifact.StorageKey,
            async (_, path, ct) =>
            {
                Assert.False(await services.GetRequiredService<StorageCleanupProcessor>().ProcessNextAsync(ct));
                Assert.True(File.Exists(path));
                return true;
            }, Ct);
        Assert.Equal(DatasetDeletionOutcome.Deleted,
            await services.GetRequiredService<IDatasetDeletionStore>().DeleteAsync(session.DatasetId, session.OwnerId, Ct));
        var retired = await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item => item.Id == artifact.Id, Ct);
        Assert.Equal(ValidatedImportArtifactState.Retired, retired.State);
        Assert.Null(retired.JobId);
        Assert.True(await storage.ExistsAsync(artifact.StorageKey, Ct));
        await DrainAsync(services);
        Assert.False(await storage.ExistsAsync(artifact.StorageKey, Ct));
        Assert.False(await db.ValidatedImportArtifacts.AnyAsync(item => item.Id == artifact.Id, Ct));
    }

    [Fact]
    public async Task Budget_ShouldSerializeDifferentOwnersAndChargeUntilPhysicalCleanup()
    {
        var a = await CreateSessionAsync();
        var b = await CreateSessionAsync();
        var limits = Options.Create(new ImportArtifactRetentionOptions { HostBudgetBytes = 2048, OwnerBudgetBytes = 2048 });
        async Task<ValidatedImportArtifact?> Reserve(ImportSession session)
        {
            await using var scope = fixture.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var store = new ValidatedImportArtifactStore(db, new OwnerWriteTransactionFactory(db), TimeProvider.System, limits);
            return await store.ReserveAsync(session.OwnerId, session.Id, session.Revision, 1024,
                DateTime.UtcNow.AddMinutes(2), Ct);
        }

        var reservations = await Task.WhenAll(Reserve(a), Reserve(b));
        var active = Assert.Single(reservations, item => item is not null)!;
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IValidatedImportArtifactStore>();
        Assert.True(await store.TryRetireReservationAsync(active.OwnerId, active.Id, Ct));
        Assert.Null(await Reserve(b));
        await DrainAsync(services);
        Assert.NotNull(await Reserve(b));
        limits.Value.HostBudgetBytes = 8192;
        Assert.Null(await Reserve(b));
        Assert.NotNull(await Reserve(a));
    }

    [Fact]
    public async Task Cleanup_ShouldWaitForTheStagingLeaseEvenWhenTheReservationHasExpired()
    {
        var session = await CreateSessionAsync();
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var store = services.GetRequiredService<IValidatedImportArtifactStore>();
        var storage = services.GetRequiredService<LocalFileStorage>();
        var reservation = Assert.IsType<ValidatedImportArtifact>(await store.ReserveAsync(session.OwnerId,
            session.Id, session.Revision, 1024, DateTime.UtcNow.AddMinutes(1), Ct));
        await using (var staged = await storage.StageAsync(new MemoryStream([1, 2, 3]), reservation.Id, null, Ct))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE validated_import_artifacts SET "CreatedAtUtc"=clock_timestamp()-interval '2 hours',
                    "ReservationExpiresAtUtc"=clock_timestamp()-interval '1 hour' WHERE "Id"={reservation.Id}
                """, Ct);
            var cleanup = services.GetRequiredService<StorageCleanupProcessor>();
            var busy = await cleanup.ProcessArtifactBatchAsync(null, 1, Ct);
            Assert.False(busy.Removed);
            Assert.Equal(reservation.Id, busy.Cursor);
            Assert.Null((await cleanup.ProcessArtifactBatchAsync(busy.Cursor, 1, Ct)).Cursor);
            Assert.True(File.Exists(staged.Path));
            Assert.True(await db.ValidatedImportArtifacts.AnyAsync(item => item.Id == reservation.Id, Ct));
        }

        await DrainAsync(services);
        Assert.False(await db.ValidatedImportArtifacts.AnyAsync(item => item.Id == reservation.Id, Ct));
    }

    [Fact]
    public async Task Expiration_ShouldRemoveUnconfirmedFilesButKeepConfirmedEvidence()
    {
        var unconfirmed = await CreateSessionAsync();
        var ready = await ReadyAsync(unconfirmed);
        var confirmed = await CreateSessionAsync();
        var assigned = await ReadyAsync(confirmed);
        await ConfirmAsync(confirmed, assigned.ValidatedRevision);
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE import_sessions SET "CreatedAtUtc"=clock_timestamp()-interval '2 hours',
                "ExpiresAtUtc"=clock_timestamp()-interval '1 hour' WHERE "Id" IN ({unconfirmed.Id},{confirmed.Id})
            """, Ct);
        var lifecycle = services.GetRequiredService<IImportSessionLifecycleStore>();
        Assert.True(await lifecycle.ExpireNextAsync(Ct));
        Assert.True(await lifecycle.ExpireNextAsync(Ct));
        await DrainAsync(services);
        var storage = services.GetRequiredService<LocalFileStorage>();
        Assert.False(await storage.ExistsAsync(ready.StorageKey, Ct));
        Assert.True(await storage.ExistsAsync(assigned.StorageKey, Ct));
        Assert.False(await db.ValidatedImportArtifacts.AnyAsync(item => item.Id == ready.Id, Ct));
        await ProcessAsync();
        Assert.Equal(ValidatedImportArtifactState.Published,
            (await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item => item.Id == assigned.Id, Ct)).State);
        await services.GetRequiredService<IDatasetDeletionStore>().DeleteAsync(confirmed.DatasetId, confirmed.OwnerId, Ct);
        await DrainAsync(services);
        Assert.False(await storage.ExistsAsync(assigned.StorageKey, Ct));
    }

    [Fact]
    public async Task RollbackAfterInstall_ShouldLeaveARecoverableReservationAndNeverRemoveTheWinner()
    {
        var session = await CreateSessionAsync();
        var active = await ReadyAsync(session);
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var store = services.GetRequiredService<IValidatedImportArtifactStore>();
        var storage = services.GetRequiredService<LocalFileStorage>();
        var reservation = Assert.IsType<ValidatedImportArtifact>(await store.ReserveAsync(session.OwnerId,
            session.Id, active.ValidatedRevision, active.SizeBytes, DateTime.UtcNow.AddMinutes(1), Ct));
        var plan = (DelimitedTextImportPlan)(await db.ImportSessions.AsNoTracking().SingleAsync(item => item.Id == session.Id, Ct)).Plan!;
        await using (var source = await storage.OpenReadAsync(active.StorageKey, Ct))
        await using (var staged = await storage.StageAsync(source, reservation.Id, null, Ct))
        {
            await Assert.ThrowsAsync<IOException>(() => store.CompleteValidationAsync(session.OwnerId, session.Id,
                reservation.Id, plan, active.SizeBytes, active.ParquetSha256!, async ct =>
                {
                    await storage.InstallAsync(staged, reservation.StorageKey, ct);
                    throw new IOException("Simulated interruption after installation.");
                }, Ct));
        }
        Assert.True(await storage.ExistsAsync(reservation.StorageKey, Ct));
        Assert.True(await store.TryRetireReservationAsync(session.OwnerId, reservation.Id, Ct));
        await DrainAsync(services);
        Assert.False(await storage.ExistsAsync(reservation.StorageKey, Ct));
        Assert.True(await storage.ExistsAsync(active.StorageKey, Ct));
        Assert.False(await store.TryRetireReservationAsync(session.OwnerId, active.Id, Ct));
    }

    [Fact]
    public async Task Retry_ShouldReuseTheFileAndFenceTheOldAttempt()
    {
        var session = await CreateSessionAsync();
        var artifact = await ReadyAsync(session);
        await ConfirmAsync(session, artifact.ValidatedRevision);
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var jobs = services.GetRequiredService<IImportJobRepository>();
        var first = Assert.IsType<ImportJobWorkItem>(await jobs.ClaimNextPendingAsync(Ct));
        var assigned = await services.GetRequiredService<IValidatedImportArtifactStore>().GetForJobAsync(first, Ct);
        var result = await ((IValidatedArtifactExecutor)services.GetRequiredService<DuckDbCsvImporter>())
            .VerifyValidatedArtifactAsync(assigned!, (DelimitedTextImportPlan)first.Job.Plan!, Ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE import_jobs SET "LeaseExpiresAtUtc"=clock_timestamp()-interval '1 second'
            WHERE "Id"={first.Job.Id}
            """, Ct);
        Assert.True(await jobs.RecoverNextExpiredAsync(Ct));
        await DrainAsync(services);
        Assert.True(await services.GetRequiredService<LocalFileStorage>().ExistsAsync(artifact.StorageKey, Ct));
        Assert.Equal(ImportJobCompletionOutcome.OwnershipLost, await jobs.CompleteAsync(first, result, Ct));
        await ProcessAsync();
        var job = await db.ImportJobs.AsNoTracking().SingleAsync(item => item.Id == first.Job.Id, Ct);
        Assert.Equal(2, job.AttemptNumber);
        Assert.Equal(ImportJobStatus.Completed, job.Status);
        Assert.Equal(artifact.StorageKey,
            (await db.DatasetVersions.AsNoTracking().SingleAsync(item => item.Id == session.DatasetVersionId, Ct)).StorageKey);
    }
}
