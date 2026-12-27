using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Repositories;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Child = AnalyticDashboard.IntegrationTests.Storage.LocalStorageNamespaceTests.Child;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class PreparedProcessTests(ApiFixture fixture) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ap-import-");
    private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(60));
    private readonly List<ImportSession> _sessions = [];
    private AsyncServiceScope _scope;
    private AppDbContext _db = null!;
    private LocalFileStorage _storage = null!;
    private CancellationToken Ct => _deadline.Token;

    public ValueTask InitializeAsync()
    {
        _scope = fixture.Services.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _storage = new LocalFileStorage(_root.FullName);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        var tx = new OwnerWriteTransactionFactory(_db);
        var queue = new StorageCleanupQueue(_db);
        var lifecycle = new ImportSessionLifecycleStore(_db, tx, queue, TimeProvider.System,
            Options.Create(new ImportSessionOptions()));
        var deletion = new DatasetDeletionStore(_db, queue, tx, TimeProvider.System);
        foreach (var session in _sessions)
        {
            await lifecycle.CancelAsync(session.Id, session.OwnerId, Ct);
            await deletion.DeleteAsync(session.DatasetId, session.OwnerId, Ct);
        }
        await DrainAsync();
        await _scope.DisposeAsync();
        _deadline.Dispose();
        _root.Delete(recursive: true);
    }

    private async Task<ImportSession> SeedAsync()
    {
        var data = "Id,Value\r\n1,ok\r\n2,done\r\n"u8.ToArray();
        var now = DateTime.UtcNow;
        var session = new ImportSession(Guid.NewGuid(), ImportSourceFormat.Csv, "data.csv",
            data.Length, now, TimeSpan.FromHours(1));
        session.MarkReady(now);
        session.SetPreview(new DelimitedTextImportPlan(
            new DelimitedTextImportConfiguration(',', CsvFileEncoding.Utf8, true, '"', '"', false),
            [new("Id", "INTEGER"), new("Value", "VARCHAR")]), now);
        _db.ImportSessions.Add(session);
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
        _sessions.Add(session);
        await _storage.SaveAsync(session.SourceStorageKey, new MemoryStream(data), Ct);
        return session;
    }

    private async Task<Child> StartAsync(ImportSession session, string operation, string gate = "none")
    {
        var child = Child.Start(_root.FullName, session.Id, "import", gate, operation);
        try
        {
            await child.SendAsync(_db.Database.GetConnectionString()!, Ct);
            if (gate is not ("none" or "lost-ack" or "rollback" or "unavailable"))
            {
                await child.ExpectAsync("paused", Ct);
            }
            return child;
        }
        catch
        {
            await child.DisposeAsync();
            throw;
        }
    }

    private async Task RunAsync(ImportSession session, string operation, string expected, string gate = "none")
    {
        await using var child = await StartAsync(session, operation, gate);
        await child.ExpectAsync(expected, Ct);
        await child.ExpectSuccessAsync(Ct);
    }

    private async Task KillAsync(Child child)
    {
        child.Kill();
        await child.WaitForExitAsync(Ct);
    }

    private async Task ResumeAsync(Child child, string expected)
    {
        await child.ContinueAsync(Ct);
        await child.ExpectAsync(expected, Ct);
        await child.ExpectSuccessAsync(Ct);
    }

    private Task<ValidatedImportArtifact> ArtifactAsync(ImportSession session) =>
        _db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(item => item.SessionId == session.Id, Ct);

    private Task<ImportSession> SessionAsync(ImportSession session) =>
        _db.ImportSessions.AsNoTracking().SingleAsync(item => item.Id == session.Id, Ct);

    private Task<ImportJob> JobAsync(ImportSession session) =>
        _db.ImportJobs.AsNoTracking().SingleAsync(item => item.DatasetVersionId == session.DatasetVersionId, Ct);

    private async Task<ValidatedImportArtifact> ValidateAsync(ImportSession session, string gate = "none")
    {
        await RunAsync(session, "validate", "Success", gate);
        var artifact = await ArtifactAsync(session);
        Assert.Equal(ValidatedImportArtifactState.Ready, artifact.State);
        Assert.True(artifact.IsReadyFor(await SessionAsync(session)));
        Assert.True(await _storage.ExistsAsync(artifact.StorageKey, Ct));
        return artifact;
    }

    private async Task<ValidatedImportArtifact> ConfirmAsync(ImportSession session)
    {
        var artifact = await ValidateAsync(session);
        await RunAsync(session, "confirm", "Accepted");
        return artifact;
    }

    private async Task AssertPublishedAsync(ImportSession session, ValidatedImportArtifact artifact, int attempt)
    {
        var job = await JobAsync(session);
        Assert.Equal(ImportJobStatus.Completed, job.Status);
        Assert.Equal(attempt, job.AttemptNumber);
        var version = await _db.DatasetVersions.AsNoTracking().SingleAsync(v => v.Id == session.DatasetVersionId, Ct);
        Assert.Equal(DatasetVersionStatus.Ready, version.Status);
        Assert.Equal(artifact.StorageKey, version.StorageKey);
        Assert.Equal(2, version.RowCount);
        Assert.Equal(ValidatedImportArtifactState.Published, (await ArtifactAsync(session)).State);
        Assert.True(await _storage.ExistsAsync(artifact.StorageKey, Ct));
    }

    private async Task ExpireLeaseAsync(ImportSession session)
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE import_jobs SET "LeaseExpiresAtUtc"=clock_timestamp()-interval '1 second'
            WHERE "DatasetVersionId"={session.DatasetVersionId}
            """, Ct);
        var jobs = new ImportJobRepository(_db, new OwnerWriteTransactionFactory(_db),
            Options.Create(new ImportJobOptions()), NullLogger<ImportJobRepository>.Instance);
        Assert.True(await jobs.RecoverNextExpiredAsync(Ct));
        _db.ChangeTracker.Clear();
    }

    private async Task ExpireReservationAsync(Guid id)
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE validated_import_artifacts SET "CreatedAtUtc"=clock_timestamp()-interval '2 hours',
                "ReservationExpiresAtUtc"=clock_timestamp()-interval '1 hour' WHERE "Id"={id}
            """, Ct);
    }

    private async Task DrainAsync()
    {
        var cleanup = new StorageCleanupProcessor(_db, _storage, _storage,
            NullLogger<StorageCleanupProcessor>.Instance, _storage);
        for (var i = 0; i < 10 && await cleanup.ProcessNextAsync(Ct); i++) {}
        foreach (var id in _storage.EnumerateWorkspaces())
        {
            await _storage.TryDeleteOrphanedWorkspaceAsync(id, Ct);
        }
    }

    [Theory]
    [InlineData("staging")]
    [InlineData("installed")]
    public async Task KilledValidation_ShouldRecoverReservedFilesAndBudget(string gate)
    {
        var session = await SeedAsync();
        var other = await SeedAsync();
        await using var validation = await StartAsync(session, "validate", gate);
        var artifact = await ArtifactAsync(session);
        Assert.Equal(ValidatedImportArtifactState.Reserved, artifact.State);
        var workspace = Assert.Single(_storage.EnumerateWorkspaces());
        Assert.Equal(artifact.Id, workspace);
        Assert.Equal(gate == "staging", File.Exists(Path.Combine(_root.FullName, ".aperture-storage",
            "workspaces", workspace.ToString("N"), "validation.parquet")));
        Assert.Equal(gate == "installed", await _storage.ExistsAsync(artifact.StorageKey, Ct));
        Assert.False(await _storage.TryDeleteOrphanedWorkspaceAsync(workspace, Ct));
        await KillAsync(validation);
        await RunAsync(other, "reserve", "denied");
        Assert.Null((await SessionAsync(session)).Plan!.ValidatedRowCount);
        Assert.False(await _db.Datasets.AnyAsync(d => d.Id == session.DatasetId, Ct));
        await ExpireReservationAsync(artifact.Id);
        await DrainAsync();
        Assert.Empty(_storage.EnumerateWorkspaces());
        Assert.Empty(_storage.EnumerateStagedFiles());
        Assert.False(await _storage.ExistsAsync(artifact.StorageKey, Ct));
        Assert.False(await _db.ValidatedImportArtifacts.AnyAsync(a => a.Id == artifact.Id, Ct));
        await RunAsync(other, "reserve", "reserved");
    }

    [Fact]
    public async Task LockedValidationOutput_ShouldKeepBudgetUntilWorkspaceCleanup()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file deletion sharing semantics.");
        var session = await SeedAsync();
        var other = await SeedAsync();
        await using var validation = await StartAsync(session, "validate", "staging");
        var artifact = await ArtifactAsync(session);
        var original = Path.Combine(_root.FullName, ".aperture-storage", "workspaces",
            artifact.Id.ToString("N"), "validation.parquet");
        using (File.OpenRead(original))
        {
            await validation.ContinueAsync(Ct);
            await validation.ExpectFailureAsync("System.IO.IOException", Ct);
            Assert.Equal(ValidatedImportArtifactState.Retired, (await ArtifactAsync(session)).State);
            Assert.False(await _storage.ExistsAsync(artifact.StorageKey, Ct));
            Assert.Null((await SessionAsync(session)).Plan!.ValidatedRowCount);
            await RunAsync(session, "cleanup", "False");
            Assert.True(File.Exists(original));
            await RunAsync(other, "reserve", "denied");
        }
        await DrainAsync();
        Assert.False(File.Exists(original));
        await RunAsync(other, "reserve", "reserved");
    }

    [Theory]
    [InlineData("committed")]
    [InlineData("workspace")]
    public async Task DeathAfterCommit_ShouldKeepReadyAndRecoverWorkspace(string gate)
    {
        var session = await SeedAsync();
        await using var validation = await StartAsync(session, "validate", gate);
        var artifact = await ArtifactAsync(session);
        Assert.True(artifact.IsReadyFor(await SessionAsync(session)));
        Assert.False(File.Exists(Path.Combine(_root.FullName, ".aperture-storage", "workspaces",
            artifact.Id.ToString("N"), "validation.parquet")));
        Assert.False(await _storage.TryDeleteOrphanedWorkspaceAsync(artifact.Id, Ct));
        await KillAsync(validation);
        await DrainAsync();
        Assert.Empty(_storage.EnumerateWorkspaces());
        await RunAsync(session, "confirm", "Accepted");
        await RunAsync(session, "worker", "True");
        await AssertPublishedAsync(session, artifact, 1);
    }

    [Fact]
    public async Task LostAcknowledgements_ShouldResolveBothCommitsWithoutRepeatingThem()
    {
        var session = await SeedAsync();
        var artifact = await ValidateAsync(session, "lost-ack");
        Assert.Equal(session.Revision + 1, (await SessionAsync(session)).Revision);
        await RunAsync(session, "confirm", "Accepted");
        await RunAsync(session, "worker", "True", "lost-ack");
        await AssertPublishedAsync(session, artifact, 1);
    }

    [Theory]
    [InlineData("validate")]
    [InlineData("worker")]
    public async Task UnavailableVerification_ShouldLeaveCommittedStateIntact(string operation)
    {
        var session = await SeedAsync();
        if (operation == "worker")
        {
            await ConfirmAsync(session);
        }
        await using var child = await StartAsync(session, operation, "unavailable");
        await child.ExpectFailureAsync("Injected unavailable outcome verification.", Ct);
        var artifact = await ArtifactAsync(session);
        await DrainAsync();
        if (operation == "validate")
        {
            Assert.True(artifact.IsReadyFor(await SessionAsync(session)));
            await RunAsync(session, "confirm", "Accepted");
            await RunAsync(session, "worker", "True");
        }
        await AssertPublishedAsync(session, artifact, 1);
    }

    [Fact]
    public async Task ConcurrentConfirm_ShouldWinOverALostValidationAcknowledgement()
    {
        var session = await SeedAsync();
        await using var validation = await StartAsync(session, "validate", "superseded");
        var artifact = await ArtifactAsync(session);
        await RunAsync(session, "confirm", "Accepted");
        await ResumeAsync(validation, "Conflict");
        await RunAsync(session, "worker", "True");
        await AssertPublishedAsync(session, artifact, 1);
    }

    [Fact]
    public async Task Rollback_ShouldLeaveOnlyRetiredEvidenceAndAllowRetry()
    {
        var session = await SeedAsync();
        await using var validation = await StartAsync(session, "validate", "rollback");
        await validation.ExpectFailureAsync("Injected failure before COMMIT.", Ct);
        var artifact = await ArtifactAsync(session);
        Assert.Equal(ValidatedImportArtifactState.Retired, artifact.State);
        Assert.Equal(session.Revision, (await SessionAsync(session)).Revision);
        Assert.True(await _storage.ExistsAsync(artifact.StorageKey, Ct));
        await DrainAsync();
        Assert.False(await _storage.ExistsAsync(artifact.StorageKey, Ct));
        await ValidateAsync(session);
    }

    [Theory]
    [InlineData("reading")]
    [InlineData("workspace")]
    [InlineData("committed")]
    public async Task KilledWorker_ShouldRecoverLeaseOrKeepPublishedFile(string gate)
    {
        var session = await SeedAsync();
        var artifact = await ConfirmAsync(session);
        await using var worker = await StartAsync(session, "worker", gate);
        if (gate != "committed")
        {
            Assert.Equal(ImportJobStatus.Running, (await JobAsync(session)).Status);
            Assert.Equal(DatasetVersionStatus.Pending,
                (await _db.DatasetVersions.AsNoTracking().SingleAsync(v => v.Id == session.DatasetVersionId, Ct)).Status);
            await ExpireLeaseAsync(session);
            await DrainAsync();
            Assert.True(await _storage.ExistsAsync(artifact.StorageKey, Ct));
            Assert.Single(_storage.EnumerateWorkspaces());
        }
        await KillAsync(worker);
        await DrainAsync();
        Assert.Empty(_storage.EnumerateWorkspaces());
        if (gate != "committed")
        {
            await RunAsync(session, "worker", "True");
        }
        await AssertPublishedAsync(session, artifact, gate == "committed" ? 1 : 2);
    }

    [Fact]
    public async Task TerminalRecovery_ShouldKeepTheFileWhileAnOldReaderIsActive()
    {
        var session = await SeedAsync();
        var artifact = await ConfirmAsync(session);
        await using var old = await StartAsync(session, "worker", "reading");
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE import_jobs SET "AttemptNumber"=3 WHERE "DatasetVersionId"={session.DatasetVersionId}
            """, Ct);
        await ExpireLeaseAsync(session);
        Assert.Equal(ImportJobStatus.Failed, (await JobAsync(session)).Status);
        Assert.Equal(ValidatedImportArtifactState.Retired, (await ArtifactAsync(session)).State);
        await RunAsync(session, "cleanup", "False");
        Assert.True(await _storage.ExistsAsync(artifact.StorageKey, Ct));
        await KillAsync(old);
        await DrainAsync();
        Assert.False(await _storage.ExistsAsync(artifact.StorageKey, Ct));
        Assert.False(await _db.ValidatedImportArtifacts.AnyAsync(a => a.Id == artifact.Id, Ct));
    }

    [Fact]
    public async Task ExpiredWorker_ShouldNotReplaceTheNewAttempt()
    {
        var session = await SeedAsync();
        var artifact = await ConfirmAsync(session);
        await using var old = await StartAsync(session, "worker", "reading");
        await ExpireLeaseAsync(session);
        await RunAsync(session, "worker", "True");
        await ResumeAsync(old, "True");
        await AssertPublishedAsync(session, artifact, 2);
    }

    [Fact]
    public async Task KilledCleanup_ShouldRetryAfterFileRemovalBeforeAccounting()
    {
        var session = await SeedAsync();
        var artifact = await ValidateAsync(session);
        await _db.ValidatedImportArtifacts.Where(a => a.Id == artifact.Id).ExecuteUpdateAsync(
            s => s.SetProperty(a => a.State, ValidatedImportArtifactState.Retired), Ct);
        await using var cleanup = await StartAsync(session, "cleanup", "removed");
        Assert.False(await _storage.ExistsAsync(artifact.StorageKey, Ct));
        Assert.Equal(ValidatedImportArtifactState.Retired, (await ArtifactAsync(session)).State);
        await KillAsync(cleanup);
        await DrainAsync();
        Assert.False(await _db.ValidatedImportArtifacts.AnyAsync(a => a.Id == artifact.Id, Ct));
    }

    [Fact]
    public async Task DifferentProcesses_ShouldSerializeHostBudget()
    {
        var a = await SeedAsync();
        var b = await SeedAsync();
        await using var first = await StartAsync(a, "reserve", "start");
        await using var second = await StartAsync(b, "reserve", "start");
        await Task.WhenAll(first.ContinueAsync(Ct), second.ContinueAsync(Ct));
        await Task.WhenAll(first.ExpectSuccessAsync(Ct), second.ExpectSuccessAsync(Ct));
        Assert.Single(await _db.ValidatedImportArtifacts.AsNoTracking().ToListAsync(Ct));
    }

    [Theory]
    [InlineData("confirm", "Accepted")]
    [InlineData("cancel", "Cancelled")]
    [InlineData("expire", "True")]
    public async Task CompetingSessionOperation_ShouldFenceStagedValidation(string operation, string expected)
    {
        var session = await SeedAsync();
        var winner = await ValidateAsync(session);
        await using var competing = await StartAsync(session, "validate", "staging");
        var pending = await _db.ValidatedImportArtifacts.AsNoTracking()
            .SingleAsync(a => a.SessionId == session.Id && a.State == ValidatedImportArtifactState.Reserved, Ct);
        if (operation == "expire")
        {
            await _db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE import_sessions SET "CreatedAtUtc"=clock_timestamp()-interval '2 hours',
                    "ExpiresAtUtc"=clock_timestamp()-interval '1 hour' WHERE "Id"={session.Id}
                """, Ct);
        }
        await RunAsync(session, operation, expected);
        await ResumeAsync(competing, "Conflict");
        await DrainAsync();
        Assert.False(await _storage.ExistsAsync(pending.StorageKey, Ct));
        if (operation == "confirm")
        {
            await RunAsync(session, "worker", "True");
            await AssertPublishedAsync(session, winner, 1);
        }
        else
        {
            Assert.False(await _storage.ExistsAsync(winner.StorageKey, Ct));
            Assert.False(await _db.ValidatedImportArtifacts.AnyAsync(a => a.SessionId == session.Id, Ct));
        }
    }

    [Fact]
    public async Task Cleanup_ShouldNotRaceAnInstallationEvenWithExpiredReservation()
    {
        var session = await SeedAsync();
        await using var validation = await StartAsync(session, "validate", "installed");
        var artifact = await ArtifactAsync(session);
        await ExpireReservationAsync(artifact.Id);
        await RunAsync(session, "cleanup", "False");
        Assert.True(await _storage.ExistsAsync(artifact.StorageKey, Ct));
        await ResumeAsync(validation, "Success");
        Assert.True((await ArtifactAsync(session)).IsReadyFor(await SessionAsync(session)));
    }

    [Fact]
    public async Task ConcurrentCleanupAndDatasetDeletion_ShouldPreserveFailedJobAccounting()
    {
        var session = await SeedAsync();
        var artifact = await ConfirmAsync(session);
        await _storage.ExecuteWithReadLeaseAsync(artifact.StorageKey, (path, _) =>
        {
            File.Delete(path);
            return Task.FromResult(true);
        }, Ct);
        await RunAsync(session, "worker", "True");
        Assert.Equal(ImportJobStatus.Failed, (await JobAsync(session)).Status);
        Assert.Equal(ValidatedImportArtifactState.Retired, (await ArtifactAsync(session)).State);
        await using var first = await StartAsync(session, "cleanup", "start");
        await using var second = await StartAsync(session, "cleanup", "start");
        await using var deletion = await StartAsync(session, "delete", "start");
        await Task.WhenAll(first.ContinueAsync(Ct), second.ContinueAsync(Ct), deletion.ContinueAsync(Ct));
        await Task.WhenAll(first.ExpectSuccessAsync(Ct), second.ExpectSuccessAsync(Ct), deletion.ExpectSuccessAsync(Ct));
        await DrainAsync();
        Assert.False(await _db.Datasets.AnyAsync(d => d.Id == session.DatasetId, Ct));
        Assert.False(await _db.ValidatedImportArtifacts.AnyAsync(a => a.Id == artifact.Id, Ct));
        Assert.False(await _storage.ExistsAsync(session.SourceStorageKey, Ct));
    }
}
