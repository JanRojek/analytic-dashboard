using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.Persistence;

public interface IValidatedImportArtifactStore
{
    // A null reservation means that the retention budget is exhausted.
    Task<ValidatedImportArtifact?> ReserveAsync(
        Guid ownerId,
        Guid sessionId,
        long expectedRevision,
        long reservedBytes,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken,
        Guid? workspaceId = null
    );

    Task<bool> IsReservedAsync(Guid ownerId, Guid reservationId, CancellationToken cancellationToken);

    Task<long> CompleteValidationAsync(
        Guid ownerId,
        Guid sessionId,
        Guid reservationId,
        DelimitedTextImportPlan plan,
        long parquetSizeBytes,
        string parquetSha256,
        Func<CancellationToken, Task> install,
        CancellationToken cancellationToken
    );

    // Returns the committed revision, null after rollback, or throws on a competing change
    // or an unavailable database. This must run in a fresh scope.
    Task<long?> ResolveValidationAsync(
        ValidatedImportArtifact reservation,
        DelimitedTextImportPlan plan,
        string parquetSha256,
        CancellationToken cancellationToken
    );

    Task<bool> TryRetireReservationAsync(
        Guid ownerId,
        Guid reservationId,
        CancellationToken cancellationToken
    );

    Task<ValidatedImportArtifact?> GetForJobAsync(
        ImportJobWorkItem workItem,
        CancellationToken cancellationToken
    );
}
