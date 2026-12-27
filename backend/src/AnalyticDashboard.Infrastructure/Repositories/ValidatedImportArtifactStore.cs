using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Common.Exceptions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Services.Import;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.Infrastructure.Repositories;

public sealed class ValidatedImportArtifactStore(
    AppDbContext dbContext,
    IOwnerWriteTransactionFactory transactionFactory,
    TimeProvider timeProvider,
    IOptions<ImportArtifactRetentionOptions> options) : IValidatedImportArtifactStore
{
    private const long BudgetLock = 0x4150455242554447;

    public async Task<ValidatedImportArtifact?> ReserveAsync(
        Guid ownerId,
        Guid sessionId,
        long expectedRevision,
        long reservedBytes,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken,
        Guid? workspaceId = null)
    {
        await using var transaction = await transactionFactory.BeginAsync(ownerId, cancellationToken);
        var session = await LockSessionAsync(ownerId, sessionId, cancellationToken);
        EnsureCurrent(session, expectedRevision);
        var artifact = ValidatedImportArtifact.Reserve(
            session, expectedRevision, reservedBytes, timeProvider.GetUtcNow().UtcDateTime, expiresAtUtc, workspaceId);

        // The global lock covers only the accounting query and reservation insert.
        // The original validation output and its staging copy can coexist.
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({BudgetLock})", cancellationToken);
        var usage = await dbContext.ValidatedImportArtifacts
            .Where(item => item.State != ValidatedImportArtifactState.Published)
            .GroupBy(item => 1)
            .Select(group => new
            {
                Host = group.Sum(item => (decimal)item.SizeBytes * (item.ParquetSha256 == null ? 2 : 1)),
                Owner = group.Sum(item => item.OwnerId == ownerId
                    ? (decimal)item.SizeBytes * (item.ParquetSha256 == null ? 2 : 1)
                    : 0)
            }).SingleOrDefaultAsync(cancellationToken);
        var required = 2m * reservedBytes;
        if ((usage?.Host ?? 0) + required > options.Value.HostBudgetBytes
            || (usage?.Owner ?? 0) + required > options.Value.OwnerBudgetBytes)
        {
            return null;
        }

        dbContext.ValidatedImportArtifacts.Add(artifact);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        dbContext.Entry(artifact).State = EntityState.Detached;
        return artifact;
    }

    public Task<bool> IsReservedAsync(Guid ownerId, Guid reservationId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return dbContext.ValidatedImportArtifacts.AnyAsync(item => item.Id == reservationId
            && item.OwnerId == ownerId && item.State == ValidatedImportArtifactState.Reserved
            && item.ReservationExpiresAtUtc > now, cancellationToken);
    }

    public async Task<long> CompleteValidationAsync(
        Guid ownerId,
        Guid sessionId,
        Guid reservationId,
        DelimitedTextImportPlan plan,
        long parquetSizeBytes,
        string parquetSha256,
        Func<CancellationToken, Task> install,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(install);
        await using var transaction = await transactionFactory.BeginAsync(ownerId, cancellationToken);
        var session = await LockSessionAsync(ownerId, sessionId, cancellationToken);
        var artifact = await dbContext.ValidatedImportArtifacts.AsNoTracking().SingleOrDefaultAsync(
            item => item.Id == reservationId && item.OwnerId == ownerId && item.SessionId == sessionId,
            cancellationToken);
        if (artifact is null || artifact.State != ValidatedImportArtifactState.Reserved
            || artifact.ReservationExpiresAtUtc <= timeProvider.GetUtcNow().UtcDateTime)
        {
            throw Conflict();
        }

        EnsureCurrent(session, artifact.ValidatedRevision - 1);
        var previousRevision = session.Revision;
        await install(cancellationToken);
        EnsureCurrent(session, previousRevision);
        if (artifact.ReservationExpiresAtUtc <= timeProvider.GetUtcNow().UtcDateTime)
        {
            throw Conflict();
        }

        var tracked = dbContext.ImportSessions.Local.SingleOrDefault(item => item.Id == sessionId);
        if (tracked is not null)
        {
            dbContext.Entry(tracked).State = EntityState.Detached;
        }

        dbContext.Attach(session);
        dbContext.Attach(artifact);
        artifact.CompleteValidation(session, plan, parquetSizeBytes, parquetSha256, timeProvider.GetUtcNow().UtcDateTime);

        // Release the partial unique index before promoting the new row. Both writes roll back together.
        await RetireSessionArtifactsAsync(dbContext, session, previousRevision, cancellationToken, artifact.Id);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        dbContext.Entry(artifact).State = EntityState.Detached;
        return session.Revision;
    }

    public async Task<long?> ResolveValidationAsync(
        ValidatedImportArtifact reservation,
        DelimitedTextImportPlan plan,
        string parquetSha256,
        CancellationToken cancellationToken)
    {
        // Wait for the original transaction to release the owner fence before reading its outcome.
        await using var transaction = await transactionFactory.BeginAsync(reservation.OwnerId, cancellationToken);
        var session = await LockSessionAsync(reservation.OwnerId, reservation.SessionId, cancellationToken);
        var current = await dbContext.ValidatedImportArtifacts.AsNoTracking().SingleOrDefaultAsync(
            item => item.Id == reservation.Id && item.OwnerId == reservation.OwnerId, cancellationToken);
        if (current is null || current.SessionId != session.Id || current.StorageKey != reservation.StorageKey
            || current.ValidatedRevision != reservation.ValidatedRevision)
        {
            throw Conflict();
        }

        if (current.State == ValidatedImportArtifactState.Reserved)
        {
            EnsureCurrent(session, reservation.ValidatedRevision - 1);
            dbContext.Attach(current);
            current.Retire();
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        EnsureCurrent(session, reservation.ValidatedRevision);
        if (!current.IsReadyFor(session) || !current.MatchesValidation(plan, reservation.SizeBytes, parquetSha256))
        {
            throw Conflict();
        }

        return current.ValidatedRevision;
    }

    public async Task<bool> TryRetireReservationAsync(
        Guid ownerId,
        Guid reservationId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await transactionFactory.BeginAsync(ownerId, cancellationToken);
        var changed = await dbContext.ValidatedImportArtifacts
            .Where(item => item.Id == reservationId && item.OwnerId == ownerId
                && item.State == ValidatedImportArtifactState.Reserved)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.State, ValidatedImportArtifactState.Retired),
                cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return changed == 1;
    }

    public async Task<ValidatedImportArtifact?> GetForJobAsync(
        ImportJobWorkItem workItem,
        CancellationToken cancellationToken)
    {
        var job = workItem.Job;
        var artifact = await dbContext.ValidatedImportArtifacts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.JobId == job.Id, cancellationToken);
        if (!job.RequiresValidatedArtifact && artifact is null)
        {
            return null;
        }

        if (artifact is null || !artifact.IsAssignedTo(job, workItem.Dataset.OwnerId, workItem.Dataset.Id)
            || workItem.Version.Id != artifact.DatasetVersionId)
        {
            throw new InvalidDataException("The job does not have its expected validated artifact.");
        }

        return artifact;
    }

    internal static Task<int> RetireSessionArtifactsAsync(
        AppDbContext context,
        ImportSession session,
        long previousRevision,
        CancellationToken cancellationToken,
        Guid? exceptId = null) =>
        context.ValidatedImportArtifacts
            .Where(item => item.OwnerId == session.OwnerId && item.SessionId == session.Id
                && item.Id != exceptId
                && (item.State == ValidatedImportArtifactState.Ready && item.ValidatedRevision == previousRevision
                    || item.State == ValidatedImportArtifactState.Reserved && item.ValidatedRevision <= previousRevision + 1))
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.State, ValidatedImportArtifactState.Retired),
                cancellationToken);

    private async Task<ImportSession> LockSessionAsync(
        Guid ownerId,
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        var sessions = await dbContext.ImportSessions.FromSqlInterpolated($"""
            SELECT * FROM import_sessions WHERE "Id" = {sessionId} AND "OwnerId" = {ownerId} FOR UPDATE
            """).AsNoTracking().ToListAsync(cancellationToken);
        return sessions.SingleOrDefault() ?? throw Conflict();
    }

    private void EnsureCurrent(ImportSession session, long expectedRevision)
    {
        if (session.Status != ImportSessionStatus.Ready || session.Revision != expectedRevision
            || session.IsExpired(timeProvider.GetUtcNow().UtcDateTime))
        {
            throw Conflict();
        }
    }

    private static OptimisticConcurrencyException Conflict() =>
        new("The import session or artifact reservation is no longer current.", new DbUpdateConcurrencyException());
}
