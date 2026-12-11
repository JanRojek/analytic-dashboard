using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;

using AnalyticDashboard.Api.Auth;
using AnalyticDashboard.Api.Contracts.Dashboards;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace AnalyticDashboard.Api.Endpoints;

internal static class DashboardThumbnailEndpoints
{
    internal static void MapDashboardThumbnailEndpoints(this RouteGroupBuilder dashboards)
    {
        const string route = "/{dashboardId:guid}/thumbnail";
        dashboards.MapPut(route, PublishAsync)
            .WithName("PublishDashboardThumbnail")
            .WithMetadata(new RequestSizeLimitAttribute(ThumbnailImage.MaxBytes))
            .Accepts<Stream>(ThumbnailImage.ContentType)
            .Produces<DashboardThumbnailResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);

        dashboards.MapGet(route, ReadAsync)
            .WithName("GetDashboardThumbnail")
            .Produces(StatusCodes.Status200OK, contentType: ThumbnailImage.ContentType)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> PublishAsync(
        Guid dashboardId,
        [FromHeader(Name = "X-Visual-Revision")] string? revision,
        [FromHeader(Name = "X-Previous-Publication-Id")] string? previous,
        ClaimsPrincipal user,
        HttpRequest request,
        DashboardThumbnailStore thumbnails,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetUserId(out var ownerId))
        {
            return Results.Unauthorized();
        }
        if (!await thumbnails.IsOwnedAsync(dashboardId, ownerId, cancellationToken))
        {
            return NotFound();
        }

        Guid? previousPublicationId = null;
        if (previous != "none")
        {
            if (!Guid.TryParseExact(previous, "D", out var id) || id == Guid.Empty)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Send the previous publication ID or 'none'."
                );
            }
            previousPublicationId = id;
        }
        if (!long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out var visualRevision))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Send a valid visual revision."
            );
        }
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType)
            || !string.Equals(mediaType.MediaType.Value, ThumbnailImage.ContentType, StringComparison.OrdinalIgnoreCase))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status415UnsupportedMediaType,
                title: "Thumbnail must be sent as image/webp."
            );
        }
        if (request.ContentLength > ThumbnailImage.MaxBytes)
        {
            return PayloadTooLarge();
        }

        var bytes = new byte[ThumbnailImage.MaxBytes + 1];
        int length;
        try
        {
            length = await request.Body.ReadAtLeastAsync(
                bytes.AsMemory(), bytes.Length, throwOnEndOfStream: false, cancellationToken);
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return PayloadTooLarge();
        }
        if (length > ThumbnailImage.MaxBytes)
        {
            return PayloadTooLarge();
        }
        if (!ThumbnailImage.IsValid(bytes.AsSpan(0, length)))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Thumbnail must be a valid static WebP image of 960 × 540 pixels."
            );
        }

        var result = await thumbnails.PublishAsync(
            dashboardId, ownerId, visualRevision, previousPublicationId, bytes.AsMemory(0, length), cancellationToken);
        return result switch
        {
            DashboardThumbnailPublicationResult.Published published =>
                Results.Ok(new DashboardThumbnailResponse(published.PublicationId)),
            DashboardThumbnailPublicationResult.NotFound => NotFound(),
            DashboardThumbnailPublicationResult.Conflict => Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The dashboard content or thumbnail publication changed, or the dashboard is empty."
            ),
            _ => throw new UnreachableException()
        };
    }

    private static async Task<IResult> ReadAsync(
        Guid dashboardId,
        Guid? publicationId,
        ClaimsPrincipal user,
        HttpResponse response,
        DashboardThumbnailStore thumbnails,
        CancellationToken cancellationToken)
    {
        response.Headers.CacheControl = "private, no-store";
        if (!user.TryGetUserId(out var ownerId))
        {
            return Results.Unauthorized();
        }

        var image = await thumbnails.ReadAsync(dashboardId, ownerId, publicationId, cancellationToken);
        if (image is null)
        {
            return NotFound();
        }

        response.Headers.CacheControl = "private, no-cache";
        response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(
            image.Bytes,
            ThumbnailImage.ContentType,
            entityTag: new EntityTagHeaderValue($"\"{image.PublicationId:D}\"")
        );
    }

    private static IResult NotFound() => Results.Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: "Dashboard thumbnail not found."
    );

    private static IResult PayloadTooLarge() => Results.Problem(
        statusCode: StatusCodes.Status413PayloadTooLarge,
        title: "Thumbnail must not exceed 512 KiB."
    );
}
