using System.Diagnostics;
using System.Security.Claims;

using AnalyticDashboard.Application.Dashboards.CreateDashboard;
using AnalyticDashboard.Application.Dashboards.DeleteDashboard;
using AnalyticDashboard.Application.Dashboards.DuplicateDashboard;
using AnalyticDashboard.Application.Dashboards.RenameDashboard;
using AnalyticDashboard.Application.Dashboards.GetDashboardById;
using AnalyticDashboard.Application.Dashboards.GetDashboards;
using AnalyticDashboard.Api.Auth;
using AnalyticDashboard.Api.Contracts;
using AnalyticDashboard.Api.Contracts.Dashboards;
using AnalyticDashboard.Application.Common.Pagination;
using AnalyticDashboard.Application.Dashboards.GetDashboardSnapshot;

using Microsoft.AspNetCore.Mvc;

using static AnalyticDashboard.Api.Endpoints.ListParameters;

namespace AnalyticDashboard.Api.Endpoints;

public static class DashboardEndpoints
{
    public static IEndpointRouteBuilder MapDashboardEndpoints(this IEndpointRouteBuilder app)
    {
        var dashboards = app
            .MapGroup("/dashboards")
            .WithTags("Dashboards")
            .RequireAuthorization()
            .ProducesProblem(
                StatusCodes.Status401Unauthorized
            )
            .ProducesProblem(
                StatusCodes.Status500InternalServerError
            );

        dashboards.MapPost("", async (
            CreateDashboardRequest request,
            CreateDashboardHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "Unauthorized",
                    detail: "The authenticated user identifier is missing or invalid."
                );
            }

            var command = new CreateDashboardCommand(
                ownerId,
                request.Name
            );

            var result = await handler.HandleAsync(
                command,
                cancellationToken
            );

            return result switch
            {
                CreateDashboardResult.Success success => CreatedDashboard(success.Id),
                CreateDashboardResult.InvalidName invalidName => InvalidName(invalidName.Message),

                _ => throw new UnreachableException()
            };
        })
        .WithName("CreateDashboard")
        .Produces<CreateDashboardResponse>(
            StatusCodes.Status201Created
        )
        .ProducesValidationProblem();

        dashboards.MapGet("", async (
            GetDashboardsHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken,
            int page = PaginationRequest.DefaultPage,
            int pageSize = PaginationRequest.DefaultPageSize,
            string? search = null,
            [FromQuery(Name = "content")] string[]? content = null,
            [FromQuery(Name = "datasetId")] string[]? datasetIds = null,
            [FromQuery(Name = "updated")] string[]? updated = null,
            string sort = nameof(DashboardSort.LastUpdated)) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "Unauthorized",
                    detail: "The authenticated user identifier is missing or invalid."
                );
            }

            if (search?.Contains('\0') == true)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["search"] = ["Search cannot contain a null character."]
                });
            }

            if (!TryParseNamedValue(sort, out DashboardSort dashboardSort))
            {
                return InvalidListParameter<DashboardSort>("sort");
            }

            if (!TryParseNamedValues(content, out DashboardContentFilter[] contentFilters))
            {
                return InvalidListParameter<DashboardContentFilter>("content");
            }

            if (!TryParseNamedValues(updated, out LastUpdatedRange[] updatedRanges))
            {
                return InvalidListParameter<LastUpdatedRange>("updated");
            }

            var sourceIds = new HashSet<Guid>();
            foreach (var value in datasetIds ?? [])
            {
                if (!Guid.TryParse(value, out var datasetId) || datasetId == Guid.Empty)
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["datasetId"] = ["Dataset IDs must be non-empty GUIDs."]
                    });
                }

                sourceIds.Add(datasetId);
            }

            var query = new GetDashboardsQuery(
                ownerId,
                new PaginationRequest(page, pageSize),
                search,
                contentFilters,
                [.. sourceIds],
                updatedRanges,
                dashboardSort
            );

            var result = await handler.HandleAsync(
                query,
                cancellationToken
            );

            return result switch
            {
                GetDashboardsResult.Success success =>
                    Results.Ok(
                        new GetDashboardsResponse(
                            success.Data.Items
                                .Select(item => new GetDashboardsResponseItem(
                                    item.Id,
                                    item.Name,
                                    item.CreatedAtUtc,
                                    item.LastUpdatedAtUtc,
                                    item.WidgetCount,
                                    item.VisualRevision,
                                    item.ThumbnailPublicationId
                                ))
                                .ToList(),
                            success.Data.Page,
                            success.Data.PageSize,
                            success.Data.TotalCount,
                            success.Data.TotalPages
                        )
                    ),

                _ => throw new UnreachableException()
            };
        })
        .WithName("GetDashboards")
        .Produces<GetDashboardsResponse>()
        .ProducesValidationProblem();

        dashboards.MapGet("/{dashboardId:guid}", async (
            Guid dashboardId,
            GetDashboardByIdHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "Unauthorized",
                    detail: "The authenticated user identifier is missing or invalid."
                );
            }

            var query = new GetDashboardByIdQuery(
                dashboardId,
                ownerId
            );

            var result = await handler.HandleAsync(
                query,
                cancellationToken
            );

            return result switch
            {
                GetDashboardByIdResult.Found found =>
                    Results.Ok(new GetDashboardByIdResponse(
                        found.Id,
                        found.Name,
                        found.Revision,
                        found.CreatedAtUtc,
                        found.LastUpdatedAtUtc,
                        found.WidgetCount,
                        found.Datasets.Select(dataset => new DashboardDatasetResponse(
                            dataset.Id,
                            dataset.Name,
                            "Original",
                            ImportSourceFormatMapper.ToResponseValue(dataset.SourceFormat)
                        )).ToArray()
                    )),

                GetDashboardByIdResult.NotFound => DashboardNotFound(),

                _ => throw new UnreachableException()
            };
        })
        .WithName("GetDashboardById")
        .Produces<GetDashboardByIdResponse>()
        .ProducesProblem(StatusCodes.Status404NotFound);


        dashboards.MapPatch("/{dashboardId:guid}", async (
            Guid dashboardId,
            RenameDashboardRequest request,
            RenameDashboardHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "Unauthorized",
                    detail: "The authenticated user identifier is missing or invalid."
                );
            }

            var result = await handler.HandleAsync(
                new RenameDashboardCommand(dashboardId, ownerId, request.Name),
                cancellationToken
            );

            return result switch
            {
                RenameDashboardResult.Success => Results.NoContent(),
                RenameDashboardResult.InvalidName invalidName => InvalidName(invalidName.Message),
                RenameDashboardResult.NotFound => DashboardNotFound(),
                _ => throw new UnreachableException()
            };
        })
        .WithName("RenameDashboard")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status404NotFound);

        dashboards.MapPost("/{dashboardId:guid}/duplicate", async (
            Guid dashboardId,
            CreateDashboardRequest request,
            DuplicateDashboardHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "Unauthorized",
                    detail: "The authenticated user identifier is missing or invalid."
                );
            }

            var result = await handler.HandleAsync(
                new DuplicateDashboardCommand(dashboardId, ownerId, request.Name),
                cancellationToken
            );

            return result switch
            {
                DuplicateDashboardResult.Success success => CreatedDashboard(success.Id),
                DuplicateDashboardResult.InvalidName invalidName => InvalidName(invalidName.Message),
                DuplicateDashboardResult.NotFound => DashboardNotFound(),
                _ => throw new UnreachableException()
            };
        })
        .WithName("DuplicateDashboard")
        .Produces<CreateDashboardResponse>(StatusCodes.Status201Created)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status404NotFound);

        dashboards.MapGet("/{dashboardId:guid}/editor-state", async (
            Guid dashboardId,
            GetDashboardSnapshotHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "Unauthorized",
                    detail: "The authenticated user identifier is missing or invalid."
                );
            }

            var query = new GetDashboardSnapshotQuery(
                dashboardId,
                ownerId
            );

            var result = await handler.HandleAsync(
                query,
                cancellationToken
            );

            return result switch
            {
                GetDashboardSnapshotResult.Success success =>
                    Results.Ok(new GetDashboardSnapshotResponse(
                        success.DashboardId,
                        success.Name,
                        success.Revision,
                        success.VisualRevision,
                        success.ThumbnailPublicationId,
                        success.Widgets
                            .Select(widget => new WidgetSnapshotResponse(
                                widget.Id,
                                widget.DatasetId,
                                widget.Type,
                                widget.Title,
                                widget.GroupByColumn,
                                widget.MeasureColumn,
                                widget.Aggregation,
                                new WidgetSnapshotLayoutResponse(
                                    widget.Layout.X,
                                    widget.Layout.Y,
                                    widget.Layout.Width,
                                    widget.Layout.Height
                                ),
                                widget.CreatedAtUtc
                            ))
                            .ToArray()
                    )),

                GetDashboardSnapshotResult.NotFound => DashboardNotFound(),

                _ => throw new UnreachableException()
            };
        })
        .WithName("GetDashboardSnapshot")
        .Produces<GetDashboardSnapshotResponse>()
        .ProducesProblem(StatusCodes.Status404NotFound);

        dashboards.MapDelete("/{dashboardId:guid}", async (
            Guid dashboardId,
            DeleteDashboardHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "Unauthorized",
                    detail: "The authenticated user identifier is missing or invalid."
                );
            }

            var command = new DeleteDashboardCommand(
                dashboardId,
                ownerId
            );

            var result = await handler.HandleAsync(
                command,
                cancellationToken
            );

            return result switch
            {
                DeleteDashboardResult.Success => Results.NoContent(),

                DeleteDashboardResult.NotFound => DashboardNotFound(),

                _ => throw new UnreachableException()
            };
        })
        .WithName("DeleteDashboard")
        .Produces(
            StatusCodes.Status204NoContent
        )
        .ProducesProblem(
            StatusCodes.Status404NotFound
        );
        dashboards.MapDashboardThumbnailEndpoints();
        return app;
    }

    private static IResult CreatedDashboard(Guid id) =>
        Results.Created($"/dashboards/{id}", new CreateDashboardResponse(id));

    private static IResult InvalidName(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["Name"] = [message]
        });

    private static IResult DashboardNotFound() =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Dashboard not found",
            detail: "The dashboard does not exist or is not accessible by the current user."
        );
}
