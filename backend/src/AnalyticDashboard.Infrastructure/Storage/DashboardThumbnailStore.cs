using System.Security.Cryptography;

using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AnalyticDashboard.Infrastructure.Storage;

public sealed class DashboardThumbnailStore(
    AppDbContext context,
    LocalFileStorage storage,
    IOwnerWriteTransactionFactory transactions,
    IServiceScopeFactory scopes,
    ILogger<DashboardThumbnailStore> logger)
{
    public sealed record UploadState(long VisualRevision, Guid? PublicationId, bool HasWidgets);

    public Task<UploadState?> GetUploadStateAsync(Guid dashboardId, Guid ownerId, CancellationToken cancellationToken) =>
        context.Dashboards
            .Where(item => item.Id == dashboardId && item.OwnerId == ownerId)
            .Select(item => new UploadState(
                item.VisualRevision,
                item.ThumbnailPublicationId,
                context.Widgets.Any(widget => widget.DashboardId == item.Id)
            ))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<DashboardThumbnailPublicationResult> PublishAsync(
        Guid dashboardId,
        Guid ownerId,
        long visualRevision,
        Guid? previousPublicationId,
        ReadOnlyMemory<byte> bytes,
        CancellationToken cancellationToken)
    {
        var publicationId = Guid.NewGuid();
        var digest = Convert.ToHexString(SHA256.HashData(bytes.Span));
        await using var guard = await storage.AcquireThumbnailLockAsync(dashboardId, cancellationToken);

        var candidate = StorageCleanupJob.ForDashboardThumbnail(dashboardId, ownerId, publicationId);
        context.StorageCleanupJobs.Add(candidate);
        await context.SaveChangesAsync(cancellationToken);
        await storage.WriteUnpublishedThumbnailAsync(dashboardId, publicationId, bytes, cancellationToken);

        var commitAttempted = false;
        try
        {
            await using var transaction = await transactions.BeginAsync(ownerId, cancellationToken);
            var dashboard = await context.Dashboards.SingleOrDefaultAsync(
                item => item.Id == dashboardId && item.OwnerId == ownerId, cancellationToken);
            if (dashboard is null)
            {
                return new DashboardThumbnailPublicationResult.NotFound();
            }
            if (dashboard.VisualRevision != visualRevision
                || dashboard.ThumbnailPublicationId != previousPublicationId
                || !await context.Widgets.AnyAsync(widget => widget.DashboardId == dashboardId, cancellationToken))
            {
                return new DashboardThumbnailPublicationResult.Conflict();
            }

            StorageCleanupQueue.StageThumbnailDeletion(context, dashboard);
            dashboard.PublishThumbnail(publicationId, digest);
            context.StorageCleanupJobs.Remove(candidate);
            await context.SaveChangesAsync(cancellationToken);
            commitAttempted = true;
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception exception) when (commitAttempted)
        {
            if (!await ConfirmPublicationAsync(dashboardId, ownerId, publicationId))
            {
                throw;
            }

            logger.LogWarning(
                "Dashboard thumbnail publication {PublicationId} was confirmed after {ErrorType}.",
                publicationId,
                exception.GetType().Name
            );
        }

        return new DashboardThumbnailPublicationResult.Published(publicationId);
    }

    public async Task<DashboardThumbnailImage?> ReadAsync(
        Guid dashboardId,
        Guid ownerId,
        Guid? expectedPublicationId,
        CancellationToken cancellationToken)
    {
        var publication = await context.Dashboards
            .Where(item => item.Id == dashboardId && item.OwnerId == ownerId)
            .Select(item => new { item.ThumbnailPublicationId, item.ThumbnailSha256 })
            .SingleOrDefaultAsync(cancellationToken);

        if (publication?.ThumbnailPublicationId is not { } id
            || expectedPublicationId is { } expected && expected != id)
        {
            return null;
        }

        byte[] bytes;
        try
        {
            await using var stream = await storage.OpenReadAsync(
                LocalFileStorage.ThumbnailKey(dashboardId, id), cancellationToken);
            if (stream.Length is <= 0 or > ThumbnailImage.MaxBytes)
            {
                return null;
            }

            bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        if (Convert.ToHexString(SHA256.HashData(bytes)) != publication.ThumbnailSha256
            || !await IsCurrentAsync(context, dashboardId, ownerId, id, cancellationToken))
        {
            return null;
        }

        return new DashboardThumbnailImage(id, bytes);
    }

    private async Task<bool> ConfirmPublicationAsync(Guid dashboardId, Guid ownerId, Guid publicationId)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var fresh = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var factory = scope.ServiceProvider.GetRequiredService<IOwnerWriteTransactionFactory>();
            await using var transaction = await factory.BeginAsync(ownerId, deadline.Token);
            return await IsCurrentAsync(fresh, dashboardId, ownerId, publicationId, deadline.Token);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                "Dashboard thumbnail publication {PublicationId} could not be verified. ErrorType {ErrorType}.",
                publicationId,
                exception.GetType().Name
            );
            return false;
        }
    }

    private static Task<bool> IsCurrentAsync(
        AppDbContext context,
        Guid dashboardId,
        Guid ownerId,
        Guid publicationId,
        CancellationToken cancellationToken) =>
        context.Dashboards.AnyAsync(
            item => item.Id == dashboardId
                && item.OwnerId == ownerId
                && item.ThumbnailPublicationId == publicationId,
            cancellationToken
        );
}
